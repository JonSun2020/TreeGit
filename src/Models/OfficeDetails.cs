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
        private sealed record Picture(string Digest, byte[] Thumbnail, double AspectRatio);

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
                    var picture = ReadPicture(path);
                    pictures.Add(picture);
                }
                return pictures.Count > 0 ? pictures.ToArray() : null;
            }

            private Picture ReadPicture(string path, bool sheet = false)
            {
                if (_pictures.TryGetValue(path, out var picture)) return picture;
                var part = _zip.GetEntry(path) ?? throw new InvalidDataException();
                if (part.IsEncrypted) throw new OfficePreviewException(old, "Encrypted");
                if ((_imageBudget -= part.Length) < 0) throw new OfficePreviewException(old, "ImageLimit");
                var bytes = new byte[part.Length];
                using var stream = part.Open();
                stream.ReadExactly(bytes);
                var thumbnail = Thumbnail(bytes, sheet, out var ratio);
                picture = new(Convert.ToHexString(SHA256.HashData(bytes)), thumbnail, ratio);
                _pictures.Add(path, picture);
                return picture;
            }

            private long _sheetPixels = 8_000_000;
            private byte[] Thumbnail(byte[] bytes, bool sheet, out double aspectRatio)
            {
                aspectRatio = 1;
                // Keep a digest even when an image is a vector object or too large to decode.
                if (_pixels <= 0 || _pictures.Count >= 100) return null;
                using var codec = SkiaSharp.SKCodec.Create(new MemoryStream(bytes, false));
                if (codec == null) return null;
                var info = codec.Info;
                var pixels = (long)info.Width * info.Height;
                if (pixels <= 0 || pixels > 12000000 || pixels > _pixels) return null;
                aspectRatio = (double)info.Width / info.Height;
                _pixels -= pixels;
                using var bitmap = SkiaSharp.SKBitmap.Decode(codec);
                if (bitmap == null) return null;
                var scale = sheet ? Math.Min(1, Math.Min(1600d / info.Width, 1000d / info.Height))
                    : Math.Min(1, Math.Min(380d / info.Width, 180d / info.Height));
                if (sheet)
                {
                    if (_sheetPixels <= 0) return null;
                    scale = Math.Min(scale, Math.Sqrt((double)_sheetPixels / pixels));
                    _sheetPixels -= (long)Math.Max(1, info.Width * scale) * (long)Math.Max(1, info.Height * scale);
                }
                using var resized = bitmap.Resize(new SkiaSharp.SKImageInfo(Math.Max(1, (int)(info.Width * scale)),
                    Math.Max(1, (int)(info.Height * scale))), SkiaSharp.SKFilterQuality.Medium);
                using var encoded = resized?.Encode(SkiaSharp.SKEncodedImageFormat.Png, 95);
                return encoded?.ToArray();
            }

            private OfficeStyle WordStyle(XElement source, Dictionary<string, XElement> styles)
            {
                var w = source.Name.Namespace;
                var items = new List<string>();
                var runs = new List<OfficeRun>();
                var offset = 0;
                var paragraph = 0;
                string fill = null, align = null;
                foreach (var p in source.DescendantsAndSelf(w + "p"))
                {
                    if (paragraph++ > 0) offset++;
                    var props = p.Element(w + "pPr");
                    var paragraphStyle = OfficeStyle.Property(props, "pStyle");
                    props = Resolve(props, paragraphStyle, null, "pPr");
                    var description = Describe(props);
                    if (description.Length > 0) items.Add(description);
                    align ??= OfficeStyle.Property(props, "jc");
                    fill ??= OfficeStyle.Property(props, "shd", "fill");
                    foreach (var run in p.Descendants(w + "r").Where(r => r.Ancestors(w + "p").FirstOrDefault() == p))
                    {
                        var length = run.Elements().Where(e => e.Name.Namespace == w).Sum(e => e.Name.LocalName switch
                        {
                            "t" => e.Value.Length, "tab" or "br" or "cr" => 1, _ => 0,
                        });
                        var properties = run.Element(w + "rPr");
                        properties = Resolve(properties, OfficeStyle.Property(properties, "rStyle"), paragraphStyle, "rPr");
                        var format = Describe(properties);
                        if (format.Length > 0 && length > 0)
                        {
                            _textRemaining -= format.Length;
                            if (_textRemaining < 0) throw new OfficePreviewException(old, "ExpandedLimit");
                            items.Add($"[{offset}…{offset + length}] {format}");
                            runs.Add(new(offset, length, OfficeStyle.ReadFont(properties, true)));
                        }
                        offset += length;
                    }
                }
                var cell = source.Element(w + "tcPr");
                if (Describe(cell) is { Length: > 0 } cellStyle) items.Add(cellStyle);
                fill ??= OfficeStyle.Property(cell, "shd", "fill");
                return items.Count == 0 ? null : new(string.Join(" · ", items), null, fill, align, runs.ToArray());

                // Direct attributes win over character styles, then paragraph styles and their bases.
                XElement Resolve(XElement direct, string first, string second, string kind)
                {
                    if (first == null && second == null) return direct;
                    var resolved = new XElement(w + kind);
                    Add(direct);
                    Inherit(first);
                    Inherit(second);
                    return resolved;

                    void Inherit(string id)
                    {
                        for (var depth = 0; depth < 16 && id != null && styles.TryGetValue(id, out var style); depth++)
                        {
                            Add(style.Element(w + kind));
                            id = OfficeStyle.Property(style, "basedOn");
                        }
                    }

                    void Add(XElement node)
                    {
                        if (node == null) return;
                        foreach (var prop in node.Elements())
                        {
                            if (prop.Name.LocalName is not ("b" or "i" or "u" or "strike" or "sz" or "color" or "highlight"
                                or "rFonts" or "jc" or "pStyle" or "rStyle" or "shd" or "vertAlign")) continue;
                            if (resolved.Element(prop.Name) == null) resolved.Add(new XElement(prop.Name, prop.Attributes()));
                        }
                    }
                }
            }

            private static OfficeStyle[] ExcelStyles(XElement root)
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
                    var number = num == 0 ? null : formats.GetValueOrDefault(num, "@" + num);
                    var key = string.Join(" · ", new[] { font.Key, fill.Key, border.Key, number, Describe(xf, true) }
                        .Where(s => !string.IsNullOrEmpty(s)));
                    if (key.Length == 0) return null;
                    var edges = string.Concat(border.Node?.Elements().Where(e => e.Attribute("style") != null)
                        .Select(e => e.Name.LocalName[0]) ?? []);
                    return new OfficeStyle(key, OfficeStyle.ReadFont(font.Node, false),
                        OfficeStyle.Property(fill.Node?.Element(ns + "patternFill"), "fgColor", "rgb"),
                        OfficeStyle.Property(xf, "alignment", "horizontal"), Number: number, Edges: edges);
                }).ToArray() ?? [];

                (XElement Node, string Key)[] Items(string key) =>
                    root.Element(ns + key)?.Elements().Select(e => (e, Describe(e, true))).ToArray() ?? [];
            }

            private static string Describe(XElement element, bool excel = false)
            {
                if (element == null) return "";
                var parts = element.Descendants().Where(e => e.Name.LocalName is
                    "b" or "i" or "u" or "strike" or "sz" or "color" or "highlight" or "rFonts" or "name" or "jc"
                    or "pStyle" or "rStyle" or "shd" or "alignment" or "fgColor" or "bgColor" or "patternFill"
                    or "left" or "right" or "top" or "bottom" or "vertAlign")
                    .Select(e =>
                    {
                        var attributes = e.Attributes().Where(a => !a.IsNamespaceDeclaration)
                            .Where(a => !excel || (a.Name.LocalName, a.Value) is not
                                (("horizontal", "general") or ("vertical", "bottom") or ("patternType", "none") or
                                ("wrapText" or "shrinkToFit" or "indent" or "textRotation", "0" or "false")))
                            .OrderBy(a => a.Name.LocalName, StringComparer.Ordinal)
                            .Select(a => a.Name.LocalName == "val" ? a.Value : $"{a.Name.LocalName}={a.Value}");
                        var value = string.Join(",", attributes);
                        if (e.Name.LocalName is "b" or "i" or "u" or "strike" && value is "1" or "true" or "val=1" or "val=true")
                            return e.Name.LocalName;
                        if (excel && e.Name.LocalName is "b" or "i" or "u" or "strike" && value is "0" or "false" or "none")
                            return "";
                        if (excel && e.Name.LocalName == "sz" && decimal.TryParse(value, System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out var size))
                            value = size.ToString("G29", System.Globalization.CultureInfo.InvariantCulture);
                        if (value.Length > 0) return $"{e.Name.LocalName}({value})";
                        return e.Name.LocalName is "b" or "i" or "u" or "strike" ? e.Name.LocalName : "";
                    }).Where(s => s.Length > 0);
                return string.Join(" ", excel ? parts.Order(StringComparer.Ordinal) : parts);
            }
        }
    }
}
