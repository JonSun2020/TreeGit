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
        private sealed partial class Package
        {
            private Dictionary<string, string> _wordParts;
            private Dictionary<string, string> _people;
            private readonly Dictionary<string, string> _digests = [];
            private long _objectBudget = 32 * 1024 * 1024;
            private byte[] _objectBuffer;
            private long _annotationBudget = 4 * 1024 * 1024;

            private static string Attribute(XElement element, string name) =>
                element.Attributes().FirstOrDefault(a => a.Name.LocalName == name)?.Value ?? "";

            private static string PlainText(XElement element) =>
                string.Concat(element.Descendants().Where(e => e.Name.LocalName is "t" or "delText").Select(e => e.Value));

            private static string RevisionMark(string type) => type switch
            {
                "ins" => "+", "del" => "−", "moveFrom" => "↗", "moveTo" => "↘", _ => "¶",
            };

            private string Join(IEnumerable<string> values)
            {
                var items = new List<string>();
                foreach (var text in values)
                {
                    token.ThrowIfCancellationRequested();
                    if ((_annotationBudget -= text.Length + 1) < 0) throw new OfficePreviewException(old, "CountLimit");
                    items.Add(text);
                }
                return items.Count == 0 ? null : string.Join("\n", items);
            }

            // Only address parts inside this package. Do not open external links or activate objects.
            private IEnumerable<(string Id, string Type, string Part)> Relationships(string source)
            {
                var slash = source.LastIndexOf('/') + 1;
                var rels = source[..slash] + "_rels/" + source[slash..] + ".rels";
                // Some writers store the rich-value relationship part with a leading slash.
                if (_zip.GetEntry(rels) == null && _zip.GetEntry("/" + rels) != null) rels = "/" + rels;
                foreach (var entry in Elements(rels, "Relationship", true))
                {
                    if (Attribute(entry, "TargetMode") == "External") continue;
                    var target = Attribute(entry, "Target");
                    if (target.Length == 0 || target.Contains(':') || target.Contains('\\')) continue;
                    var part = new Uri(new Uri("https://package.invalid/" + source), target);
                    if (part.Host != "package.invalid") continue;
                    var type = Attribute(entry, "Type");
                    yield return (Attribute(entry, "Id"), type[(type.LastIndexOf('/') + 1)..],
                        Uri.UnescapeDataString(part.AbsolutePath[1..]));
                }
            }

            private string ObjectDigest(string path)
            {
                if (_digests.TryGetValue(path, out var digest)) return digest;
                var entry = _zip.GetEntry(path) ?? throw new InvalidDataException();
                if ((_objectBudget -= entry.Length) < 0) throw new OfficePreviewException(old, "ObjectLimit");
                using var stream = entry.Open();
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                _objectBuffer ??= new byte[65536];
                for (long remaining = entry.Length; remaining > 0;)
                {
                    token.ThrowIfCancellationRequested();
                    var count = (int)Math.Min(remaining, _objectBuffer.Length);
                    stream.ReadExactly(_objectBuffer, 0, count);
                    hash.AppendData(_objectBuffer, 0, count);
                    remaining -= count;
                }
                digest = $"{Path.GetFileName(path)} · {entry.Length:N0} B · SHA-256 {Convert.ToHexString(hash.GetHashAndReset())}";
                _digests.Add(path, digest);
                return digest;
            }

            private string WordObjects(XElement source)
            {
                return Join(Descriptions());

                IEnumerable<string> Descriptions()
                {
                    foreach (var item in source.Descendants())
                    {
                        if (item.Name.LocalName == "oMath")
                            yield return "∑ " + PlainText(item);
                        if (item.Name.LocalName is not ("OLEObject" or "chart" or "relIds")) continue;
                        _wordParts ??= Relationships("word/document.xml").ToDictionary(p => p.Id, p => p.Part);
                        foreach (var id in item.Attributes().Where(a => a.Name.LocalName is "id" or "dm" or "lo" or "qs" or "cs"))
                            if (_wordParts.TryGetValue(id.Value, out var part))
                                yield return ObjectDigest(part);
                    }
                }
            }

            private void ReadSheetDetails(string path, Sheet cells)
            {
                var objects = new List<string>();
                var threadedComments = new List<string>();
                foreach (var (_, type, part) in Relationships(path))
                {
                    if (type == "comments")
                    {
                        var authors = Elements(part, "author").Select(e => e.Value).ToArray();
                        foreach (var note in Elements(part, "comment"))
                        {
                            var address = ParseAddress(Attribute(note, "ref"));
                            var author = authors[(int)note.Attribute("authorId")];
                            cells.TryGetValue(address, out var cell);
                            cells[address] = cell with { Comment = Join([author + " · " + PlainText(note)]) };
                        }
                    }
                    else if (type == "threadedComment")
                        threadedComments.Add(part);
                    else if (type == "drawing")
                        ReadDrawing(part, cells, objects);
                    else if (type is "oleObject" or "package" or "chart" or "pivotTable")
                        objects.Add(ObjectDigest(part));
                }
                // Threaded notes also ship with a compatibility comment. Prefer the
                // actual conversation for those cells, regardless of relationship order.
                foreach (var part in threadedComments)
                {
                    _people ??= Relationships("xl/workbook.xml").Where(r => r.Type == "person")
                        .SelectMany(r => Elements(r.Part, "person"))
                        .ToDictionary(e => Attribute(e, "id"), e => Attribute(e, "displayName"));
                    foreach (var thread in Elements(part, "threadedComment").GroupBy(e => Attribute(e, "ref")))
                    {
                        var address = ParseAddress(thread.Key);
                        var comments = thread.Select(e =>
                        {
                            var author = _people.GetValueOrDefault(Attribute(e, "personId"), "");
                            var body = e.Elements().FirstOrDefault(t => t.Name.LocalName == "text")?.Value;
                            return $"{author} · {body}";
                        });
                        cells.TryGetValue(address, out var cell);
                        cells[address] = cell with { Comment = Join(comments) };
                    }
                }
                cells.Objects = Join(objects);
            }
        }
    }
}
