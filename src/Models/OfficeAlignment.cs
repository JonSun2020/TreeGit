using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;

namespace SourceGit.Models
{
    internal static partial class OfficeComparison
    {
        private readonly record struct Axis(int Old, int New);

        // Match columns by header, then rows by the strongest shared, unique column
        // (typically the item number). Keep positional comparisons for ambiguous keys.
        private static Axis[] AlignAxis(Sheet a, Sheet b, bool columns, Axis[] fields = null)
        {
            var left = Labels(a);
            var right = Labels(b);
            var x = left.Keys.Order().ToArray();
            var y = right.Keys.Order().ToArray();
            if (x.Length == 0 || y.Length == 0) return ByAddress();
            if (!columns)
            {
                var best = 0;
                foreach (var field in fields.Where(f => f.Old > 0 && f.New > 0).Take(16))
                {
                    var oldKeys = Column(a, x, field.Old);
                    var newKeys = Column(b, y, field.New);
                    var matches = oldKeys.Values.Intersect(newKeys.Values).Count();
                    if (matches <= best || matches * 2 < System.Math.Min(x.Length, y.Length)) continue;
                    best = matches;
                    left = oldKeys;
                    right = newKeys;
                    if (best == System.Math.Min(x.Length, y.Length)) break;
                }
                if (best == 0) return ByAddress();
            }
            else if (left.Values.Distinct().Count() != x.Length || right.Values.Distinct().Count() != y.Length)
            {
                return ByAddress();
            }
            var pairings = MergeConflictComparison.AlignLines(
                x.Select(i => left.GetValueOrDefault(i, "")).ToArray(),
                y.Select(i => right.GetValueOrDefault(i, "")).ToArray());
            var aligned = pairings.Select(p => new Axis(p.Old < 0 ? 0 : x[p.Old], p.New < 0 ? 0 : y[p.New])).ToArray();
            if (x.Length == y.Length && (!aligned.Any(p => p.Old == 0 || p.New == 0) ||
                aligned.Count(p => p.Old > 0 && p.New > 0 && p.Old != p.New &&
                    left.TryGetValue(p.Old, out var match) && match == right.GetValueOrDefault(p.New)) < 2))
                return ByAddress();
            if (!aligned.Any(p => p.Old > 0 && p.New > 0 && p.Old != p.New &&
                left.TryGetValue(p.Old, out var label) && label.Length > 0 && label == right.GetValueOrDefault(p.New)))
                return ByAddress();
            return aligned;

            Axis[] ByAddress() => x.Union(y).Order().Select(i => new Axis(i, i)).ToArray();

            Dictionary<int, string> Labels(Sheet sheet)
            {
                var result = new Dictionary<int, string>();
                foreach (var (key, cell) in sheet)
                    result.TryAdd(columns ? key.Column : key.Row, cell.Value ?? cell.Formula ?? "");
                if (!columns)
                    foreach (var row in sheet.Layout.SizedRows) result.TryAdd(row, "");
                return result;
            }

            static Dictionary<int, string> Column(Sheet sheet, int[] indices, int col)
            {
                var result = new Dictionary<int, string>();
                var unique = new HashSet<string>();
                foreach (var row in indices)
                {
                    if (!sheet.TryGetValue((row, col), out var cell) || string.IsNullOrEmpty(cell.Value)) continue;
                    if (!unique.Add(cell.Value)) return [];
                    result[row] = cell.Value;
                }
                return result;
            }
        }

        private static Axis[] Extend(Axis[] axis, SortedSet<int> numbers)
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

        private static void CompareSheet(List<OfficeRow> rows, string name, Sheet a, Sheet b, CancellationToken token)
        {
            var columns = AlignAxis(a, b, true);
            var lines = AlignAxis(a, b, false, columns);
            // A width can be the only edit on a sheet. Add a comparison position
            // for blank columns after aligning data, so they never become header keys.
            var blankWidths = new HashSet<int>();
            if (a.Layout.SizedColumns.Any() || b.Layout.SizedColumns.Any())
            {
                var used = columns.SelectMany(c => new[] { c.Old, c.New }).ToHashSet();
                blankWidths = a.Layout.SizedColumns.Union(b.Layout.SizedColumns)
                    .Where(c => !used.Contains(c) && a.Layout.Width(c) != b.Layout.Width(c)).ToHashSet();
                if (blankWidths.Count > 0)
                {
                    columns = Extend(columns, new SortedSet<int>(blankWidths));
                    if (lines.Length == 0) lines = [new Axis(1, 1)];
                }
            }
            var start = rows.Count;
            var pictures = a.Pictures.Count + b.Pictures.Count > 0;
            if (pictures)
                AddSheetPictures(rows, name, a, b, ref columns, ref lines);
            // Keep sparse sheets sparse even for distant coordinates.
            var oldCells = Map(a, true);
            var newCells = Map(b, false);
            var resizedColumns = new HashSet<int>();
            var defaultWidthReported = false;
            var defaultHeightReported = false;
            var positions = oldCells.Keys.Union(newCells.Keys).Concat(HeightChanges())
                .Concat(BlankWidthChanges()).Order();
            foreach (var pos in positions)
            {
                token.ThrowIfCancellationRequested();
                if (pos.Column < 0)
                {
                    var axis = lines[pos.Row];
                    var before = a.Layout.Height(axis.Old);
                    var after = b.Layout.Height(axis.New);
                    var kind = a.Layout.HasHeight(axis.Old) || b.Layout.HasHeight(axis.New) ? "RowHeight" : "DefaultHeight";
                    var label = axis.Old == axis.New ? axis.Old.ToString() : $"{axis.Old} → {axis.New}";
                    rows.Add(new(name, label, Points(before), Points(after))
                    {
                        Kind = kind, Line = pos.Row + 1, OldRow = axis.Old, NewRow = axis.New,
                        OldHeight = before, NewHeight = after,
                    });
                    continue;
                }
                var hasOld = oldCells.TryGetValue(pos, out var left);
                var hasNew = newCells.TryGetValue(pos, out var right);
                var line = lines[pos.Row];
                var col = columns[pos.Column];
                var first = hasOld ? Address((line.Old, col.Old)) : null;
                var last = hasNew ? Address((line.New, col.New)) : null;
                var address = first != null && last != null && first != last ? $"{first} → {last}" : first ?? last;
                address ??= ColumnName(Math.Max(col.Old, col.New));
                var formula = left.Formula != null || right.Formula != null;
                var oldWidth = (col.Old == 0 ? b : a).Layout.Width(col.Old == 0 ? col.New : col.Old);
                var newWidth = col.New == 0 ? oldWidth : b.Layout.Width(col.New);
                var oldHeight = (line.Old == 0 ? b : a).Layout.Height(line.Old == 0 ? line.New : line.Old);
                var newHeight = line.New == 0 ? oldHeight : b.Layout.Height(line.New);
                if (formula) Add("  ƒx", left.Formula, right.Formula, "Formula");
                if (oldWidth != newWidth && resizedColumns.Add(pos.Column))
                {
                    var custom = a.Layout.HasWidth(col.Old) || b.Layout.HasWidth(col.New);
                    if (custom || !defaultWidthReported)
                        Add("", $"{oldWidth} px", $"{newWidth} px", custom ? "ColumnWidth" : "DefaultWidth");
                    if (!custom) defaultWidthReported = true;
                }
                var styled = left.Style?.Key != right.Style?.Key && (hasOld && hasNew || left.Value == null && right.Value == null && !formula);
                if (left.Value != null || right.Value != null || styled)
                {
                    var typed = left.Value != null && right.Value != null && left.Type != right.Type;
                    var equivalent = left.Type == "n" && right.Type == "n" && left.Value != right.Value &&
                        decimal.TryParse(left.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var x) &&
                        decimal.TryParse(right.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var y) && x == y &&
                        double.TryParse(left.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var dx) &&
                        double.TryParse(right.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var dy) && dx == dy;
                    Add(formula ? "  ⓥ" : "", typed ? $"[{left.Type}] {left.Value}" : left.Value,
                        typed ? $"[{right.Type}] {right.Value}" : equivalent ? left.Value : right.Value, styled ? "Format" : "Content");
                }
                if (left.Comment != null || right.Comment != null)
                    Add("", left.Comment, right.Comment, "Comment");

                void Add(string suffix, string before, string after, string kind) =>
                    rows.Add(new(name, address + suffix, before, after)
                    {
                        Line = pos.Row + 1, Column = pos.Column + 1, Kind = kind,
                        OldCellValue = left.Value, NewCellValue = right.Value,
                        OldStyle = left.Style, NewStyle = right.Style,
                        OldWidth = oldWidth, NewWidth = newWidth, OldHeight = oldHeight, NewHeight = newHeight,
                        OldRow = line.Old, NewRow = line.New, OldColumn = col.Old, NewColumn = col.New,
                    });
            }

            if (pictures)
            {
                var ordered = rows.GetRange(start, rows.Count - start).OrderBy(r => r.Line).ThenBy(r => r.Column).ToArray();
                rows.RemoveRange(start, rows.Count - start);
                rows.AddRange(ordered);
            }

            static string Points(double pixels) => (pixels * .75).ToString("0.###", CultureInfo.InvariantCulture) + " pt";

            IEnumerable<(int Row, int Column)> BlankWidthChanges()
            {
                if (blankWidths.Count == 0) yield break;
                for (var i = 0; i < columns.Length; i++)
                    if (blankWidths.Contains(columns[i].Old) || blankWidths.Contains(columns[i].New))
                        yield return (0, i);
            }

            IEnumerable<(int Row, int Column)> HeightChanges()
            {
                for (var n = 0; n < lines.Length; n++)
                {
                    var axis = lines[n];
                    if (axis.Old == 0 || axis.New == 0) continue;
                    if (Math.Abs(a.Layout.Height(axis.Old) - b.Layout.Height(axis.New)) < .001) continue;
                    if (!a.Layout.HasHeight(axis.Old) && !b.Layout.HasHeight(axis.New))
                    {
                        if (defaultHeightReported) continue;
                        defaultHeightReported = true;
                    }
                    yield return (n, -1);
                }
            }

            Dictionary<(int Row, int Column), Cell> Map(Sheet sheet, bool old)
            {
                var rowIndex = Index(lines);
                var columnIndex = Index(columns);
                return sheet.ToDictionary(item => (rowIndex[item.Key.Row], columnIndex[item.Key.Column]), item => item.Value);

                Dictionary<int, int> Index(Axis[] axis)
                {
                    var map = new Dictionary<int, int>();
                    for (var i = 0; i < axis.Length; i++)
                    {
                        var n = old ? axis[i].Old : axis[i].New;
                        if (n > 0) map.Add(n, i);
                    }
                    return map;
                }
            }
        }
    }
}
