using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

namespace SourceGit.Models
{
    internal sealed record SheetImage(int Row, int Column, double X, double Y, double Width, double Height,
        int LastRow, int LastColumn, string Digest, byte[] Bytes, int Order)
    {
        public string Description => FormattableString.Invariant(
            $"{OfficeComparison.Address((Row, Column))}  +({X:0.##}, {Y:0.##})  ·  {Width:0.##} × {Height:0.##} px  ·  {Digest[..12]}");
    }

    internal static partial class OfficeComparison
    {
        private static void AddSheetPictures(List<OfficeRow> rows, string name, Sheet a, Sheet b,
            ref Axis[] columns, ref Axis[] lines)
        {
            var images = a.Pictures.Concat(b.Pictures).ToArray();
            // Pad blank tracks only around the pictures. A distant anchor must never materialize a dense sheet.
            var rowNumbers = Numbers(images.Select(p => (p.Row, p.LastRow)));
            var columnNumbers = Numbers(images.Select(p => (p.Column, p.LastColumn)));
            var y = lines = Extend(lines, rowNumbers);
            var x = columns = Extend(columns, columnNumbers);
            var ys = y.Select((axis, i) => (axis, i)).Where(t => rowNumbers.Contains(t.axis.Old) || rowNumbers.Contains(t.axis.New)).ToArray();
            var xs = x.Select((axis, i) => (axis, i)).Where(t => columnNumbers.Contains(t.axis.Old) || columnNumbers.Contains(t.axis.New)).ToArray();
            for (var i = 0; i < Math.Max(xs.Length, ys.Length); i++)
            {
                var row = ys[Math.Min(i, ys.Length - 1)];
                var col = xs[Math.Min(i, xs.Length - 1)];
                rows.Add(At(row.i, col.i, null, null) with { Kind = "Track" });
            }

            // Reserve exact matches first so adding an image before existing ones does not renumber the diff.
            var available = b.Pictures.ToList();
            var matches = new SheetImage[a.Pictures.Count];
            Match((p, q) => p.Digest == q.Digest && p.Row == q.Row && p.Column == q.Column &&
                p.X == q.X && p.Y == q.Y && p.Width == q.Width && p.Height == q.Height);
            Match((p, q) => p.Digest == q.Digest);
            Match((p, q) => p.Row == q.Row && p.Column == q.Column);
            foreach (var p in a.Pictures) Add(p, matches[p.Order]);
            foreach (var q in available) Add(null, q);

            void Match(Func<SheetImage, SheetImage, bool> same)
            {
                foreach (var p in a.Pictures)
                {
                    if (matches[p.Order] != null) continue;
                    var index = available.FindIndex(q => same(p, q));
                    if (index < 0) continue;
                    matches[p.Order] = available[index];
                    available.RemoveAt(index);
                }
            }

            void Add(SheetImage p, SheetImage q)
            {
                var row = Array.FindIndex(y, t => p != null ? t.Old == p.Row : t.New == q.Row);
                var col = Array.FindIndex(x, t => p != null ? t.Old == p.Column : t.New == q.Column);
                rows.Add(At(row, col, p?.Description, q?.Description) with
                {
                    Kind = "Picture", OldPicture = p, NewPicture = q, OldImage = p?.Bytes, NewImage = q?.Bytes,
                });
            }

            OfficeRow At(int i, int j, string before, string after)
            {
                var row = y[i];
                var col = x[j];
                return new(name, Address((Math.Max(row.Old, row.New), Math.Max(col.Old, col.New))), before, after)
                {
                    Line = i + 1, Column = j + 1, OldRow = row.Old, NewRow = row.New,
                    OldColumn = col.Old, NewColumn = col.New,
                    OldWidth = col.Old == 0 ? b.Layout.Width(col.New) : a.Layout.Width(col.Old),
                    NewWidth = col.New == 0 ? a.Layout.Width(col.Old) : b.Layout.Width(col.New),
                    OldHeight = row.Old == 0 ? b.Layout.Height(row.New) : a.Layout.Height(row.Old),
                    NewHeight = row.New == 0 ? a.Layout.Height(row.Old) : b.Layout.Height(row.New),
                };
            }

            static SortedSet<int> Numbers(IEnumerable<(int Start, int End)> spans)
            {
                var result = new SortedSet<int>();
                foreach (var (first, last) in spans)
                    for (var i = first <= 256 ? 1 : first; i <= last; i++) result.Add(i);
                return result;
            }

            static Axis[] Extend(Axis[] axis, SortedSet<int> numbers)
            {
                var result = new List<Axis>();
                int left = 0, right = 0;
                foreach (var t in axis)
                {
                    Fill(t.Old == 0 ? left + 1 : t.Old, t.New == 0 ? right + 1 : t.New);
                    result.Add(t);
                    if (t.Old != 0) left = t.Old;
                    if (t.New != 0) right = t.New;
                }
                Fill(numbers.Max + 1, numbers.Max + 1);
                return result.ToArray();

                void Fill(int stopLeft, int stopRight)
                {
                    if (left + 1 >= stopLeft && right + 1 >= stopRight) return;
                    var l = left + 1 < stopLeft ? numbers.GetViewBetween(left + 1, stopLeft - 1).ToArray() : [];
                    var r = right + 1 < stopRight ? numbers.GetViewBetween(right + 1, stopRight - 1).ToArray() : [];
                    for (var i = 0; i < Math.Max(l.Length, r.Length); i++)
                        result.Add(new(i < l.Length ? l[i] : 0, i < r.Length ? r[i] : 0));
                }
            }
        }

        private sealed partial class Package
        {
            private int _drawingSteps = 30000;
            private int _drawingCount;

            private void ReadDrawing(string part, Sheet sheet, List<string> objects)
            {
                var links = Relationships(part).ToArray();
                var media = links.Where(r => r.Type == "image").ToDictionary(r => r.Id, r => r.Part);
                var drawing = Elements(part, "wsDr").Single();
                foreach (var anchor in drawing.Elements().ToArray())
                {
                    token.ThrowIfCancellationRequested();
                    var pic = Child(anchor, "pic");
                    var blip = pic?.Descendants().FirstOrDefault(e => e.Name.LocalName == "blip");
                    if (blip == null || !media.TryGetValue(Attribute(blip, "embed"), out var path)) continue;
                    if (++_drawingCount > 500) throw new OfficePreviewException(old, "DrawingLimit");
                    var from = Child(anchor, "from");
                    var to = Child(anchor, "to");
                    var pos = Child(anchor, "pos");
                    var ext = Child(anchor, "ext");
                    if (from == null && pos == null || to == null && ext == null) throw new InvalidDataException();
                    var horizontal = Axis(true, sheet.Layout.Width, 16384);
                    var vertical = Axis(false, sheet.Layout.Height, 1048576);
                    var image = ReadPicture(path, true);
                    sheet.Pictures.Add(new(vertical.Start, horizontal.Start, horizontal.Offset, vertical.Offset,
                        horizontal.Size, vertical.Size, vertical.End, horizontal.End, image.Digest, image.Thumbnail, sheet.Pictures.Count));
                    anchor.Remove();

                    (int Start, double Offset, double Size, int End) Axis(bool x, Func<int, double> pitch, int max)
                    {
                        var field = x ? "col" : "row";
                        var start = from == null ? 1 : Index(from);
                        var offset = from == null ? Pixels(pos.Attribute(x ? "x" : "y")?.Value) : Offset(from);
                        if (start < 1 || start > max) throw new InvalidDataException();
                        while (offset >= pitch(start) && start < max)
                        {
                            Step();
                            offset -= pitch(start++);
                        }
                        var end = start;
                        double size;
                        if (to != null)
                        {
                            end = Index(to);
                            if (end < start || end > max) throw new InvalidDataException();
                            size = Offset(to) - offset;
                            for (var n = start; n < end; n++)
                            {
                                Step();
                                size += pitch(n);
                            }
                        }
                        else size = Pixels(ext.Attribute(x ? "cx" : "cy")?.Value);
                        if (size <= 0 || size > 100000 || Math.Abs(offset) > 100000)
                            throw new OfficePreviewException(old, "DrawingLimit");
                        end = start;
                        var remaining = offset + size;
                        while (remaining > pitch(end) && end < max)
                        {
                            Step();
                            remaining -= pitch(end++);
                        }
                        return (start, offset, size, end);

                        int Index(XElement node) => checked(((int?)Child(node, field) ?? throw new InvalidDataException()) + 1);
                        double Offset(XElement node) => Pixels(Child(node, field + "Off")?.Value ?? "0");
                        static double Pixels(string emu) => long.Parse(emu ?? throw new InvalidDataException(),
                            System.Globalization.CultureInfo.InvariantCulture) / 9525d;
                        void Step()
                        {
                            if (--_drawingSteps < 0) throw new OfficePreviewException(old, "DrawingLimit");
                        }
                    }
                }
                // Keep chart/shape changes separate. A picture-only edit must not also change the object count.
                if (drawing.HasElements)
                {
                    var xml = string.Concat(drawing.Elements().Select(e => e.ToString(SaveOptions.DisableFormatting)));
                    objects.Add("Drawing · SHA-256 " + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(xml))));
                }
                var remainingIds = drawing.Descendants().Attributes().Where(a => a.Name.LocalName == "embed")
                    .Select(a => a.Value).ToHashSet();
                foreach (var link in links)
                    if (link.Type is "chart" or "diagramData" or "oleObject" || link.Type == "image" && remainingIds.Contains(link.Id))
                        objects.Add(ObjectDigest(link.Part));

                static XElement Child(XElement node, string name) => node.Elements().FirstOrDefault(e => e.Name.LocalName == name);
            }
        }
    }
}
