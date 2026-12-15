using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Xml.Linq;

namespace SourceGit.Models
{
    internal static partial class OfficeComparison
    {
        private sealed record Picture(string Digest, byte[] Thumbnail);

        private static void ComparePictures(List<OfficeRow> rows, string location, int line, Picture[] before, Picture[] after)
        {
            if (before == null && after == null) return;
            before ??= [];
            after ??= [];
            var pairs = MergeConflictComparison.AlignLines(before.Select(p => p.Digest).ToArray(), after.Select(p => p.Digest).ToArray());
            foreach (var (i, j) in pairs)
            {
                var a = i < 0 ? null : before[i];
                var b = j < 0 ? null : after[j];
                rows.Add(new("", location + " · #" + (Math.Max(i, j) + 1), a?.Digest, b?.Digest)
                {
                    Line = line, Kind = "Picture", OldImage = a?.Thumbnail, NewImage = b?.Thumbnail,
                });
            }
        }

        private sealed partial class Package
        {
            private readonly Dictionary<string, Picture> _pictures = [];
            private long _imageBudget = 32 * 1024 * 1024;
            private long _pixels = 64000000;

            private Picture[] Pictures(XElement source, Dictionary<string, string> targets)
            {
                var pictures = new List<Picture>();
                foreach (var link in source.Descendants().Where(e => e.Name.LocalName is "blip" or "imagedata"))
                {
                    token.ThrowIfCancellationRequested();
                    var id = link.Attributes().FirstOrDefault(a => a.Name.LocalName is "embed" or "id")?.Value;
                    if (id == null || !targets.TryGetValue(id, out var target)) continue;
                    var path = target.StartsWith('/') ? target[1..] : "word/" + target;
                    if (!path.StartsWith("word/media/", StringComparison.Ordinal)) continue;
                    if (!_pictures.TryGetValue(path, out var picture))
                    {
                        var part = _zip.GetEntry(path) ?? throw new InvalidDataException();
                        if ((_imageBudget -= part.Length) < 0) throw new OfficePreviewException(old, "ImageLimit");
                        var bytes = new byte[part.Length];
                        using var stream = part.Open();
                        stream.ReadExactly(bytes);
                        picture = new(Convert.ToHexString(SHA256.HashData(bytes)), Thumbnail(bytes));
                        _pictures.Add(path, picture);
                    }
                    pictures.Add(picture);
                }
                return pictures.Count > 0 ? pictures.ToArray() : null;
            }

            private byte[] Thumbnail(byte[] bytes)
            {
                // Keep a digest even when an image is a vector object or too large to decode.
                if (_pixels <= 0 || _pictures.Count >= 100) return null;
                using var codec = SkiaSharp.SKCodec.Create(new MemoryStream(bytes, false));
                if (codec == null) return null;
                var info = codec.Info;
                var pixels = (long)info.Width * info.Height;
                if (pixels <= 0 || pixels > 12000000 || pixels > _pixels) return null;
                _pixels -= pixels;
                using var bitmap = SkiaSharp.SKBitmap.Decode(codec);
                if (bitmap == null) return null;
                var scale = Math.Min(1, Math.Min(380d / info.Width, 180d / info.Height));
                using var resized = bitmap.Resize(new SkiaSharp.SKImageInfo(Math.Max(1, (int)(info.Width * scale)),
                    Math.Max(1, (int)(info.Height * scale))), SkiaSharp.SKFilterQuality.Medium);
                using var encoded = resized?.Encode(SkiaSharp.SKEncodedImageFormat.Png, 95);
                return encoded?.ToArray();
            }

            private static string WordStyle(XElement source)
            {
                var w = source.Name.Namespace;
                var items = new List<string>();
                var offset = 0;
                foreach (var node in source.Descendants())
                {
                    if (node.Name == w + "pPr" || node.Name == w + "tcPr")
                    {
                        var style = Describe(node);
                        if (style.Length > 0) items.Add(style);
                    }
                    if (node.Name != w + "r") continue;
                    var length = node.Elements(w + "t").Sum(t => t.Value.Length);
                    var format = Describe(node.Element(w + "rPr"));
                    if (format.Length > 0) items.Add($"[{offset + 1}…{offset + length}] {format}");
                    offset += length;
                }
                return items.Count > 0 ? string.Join(" · ", items) : null;
            }

            private static string[] ExcelStyles(XElement root)
            {
                if (root == null) return [];
                var ns = root.Name.Namespace;
                var fonts = Items("fonts");
                var fills = Items("fills");
                var borders = Items("borders");
                var formats = root.Element(ns + "numFmts")?.Elements().ToDictionary(
                    e => (int)e.Attribute("numFmtId"), e => (string)e.Attribute("formatCode")) ?? [];
                return root.Element(ns + "cellXfs")?.Elements(ns + "xf").Select(xf =>
                {
                    var font = fonts.ElementAtOrDefault((int?)xf.Attribute("fontId") ?? 0);
                    var fill = fills.ElementAtOrDefault((int?)xf.Attribute("fillId") ?? 0);
                    var border = borders.ElementAtOrDefault((int?)xf.Attribute("borderId") ?? 0);
                    var num = (int?)xf.Attribute("numFmtId") ?? 0;
                    var number = num == 0 ? null : "numFmt=" + formats.GetValueOrDefault(num, num.ToString());
                    var style = string.Join(" · ", new[] { font, fill, border, number, Describe(xf) }
                        .Where(s => !string.IsNullOrEmpty(s)));
                    return style.Length == 0 ? null : style;
                }).ToArray() ?? [];

                string[] Items(string key) => root.Element(ns + key)?.Elements().Select(Describe).ToArray() ?? [];
            }

            private static string Describe(XElement element)
            {
                if (element == null) return "";
                return string.Join(" ", element.Descendants().Where(e => e.Name.LocalName is
                    "b" or "i" or "u" or "strike" or "sz" or "color" or "highlight" or "rFonts" or "name" or "jc"
                    or "pStyle" or "rStyle" or "shd" or "alignment" or "fgColor" or "bgColor" or "patternFill"
                    or "left" or "right" or "top" or "bottom" or "vertAlign")
                    .Select(e =>
                    {
                        var attributes = e.Attributes().Where(a => !a.IsNamespaceDeclaration)
                            .OrderBy(a => a.Name.LocalName, StringComparer.Ordinal)
                            .Select(a => a.Name.LocalName == "val" ? a.Value : $"{a.Name.LocalName}={a.Value}");
                        var value = string.Join(",", attributes);
                        if (e.Name.LocalName is "b" or "i" or "u" or "strike" && value is "1" or "true" or "val=1" or "val=true")
                            return e.Name.LocalName;
                        if (value.Length > 0) return $"{e.Name.LocalName}({value})";
                        return e.Name.LocalName is "b" or "i" or "u" or "strike" ? e.Name.LocalName : "";
                    }).Where(s => s.Length > 0));
            }
        }
    }
}
