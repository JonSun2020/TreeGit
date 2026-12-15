using System.Collections.Generic;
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

        private static void CompareSheet(List<OfficeRow> rows, string name, Sheet a, Sheet b, CancellationToken token)
        {
            var columns = AlignAxis(a, b, true);
            var lines = AlignAxis(a, b, false, columns);
            // Keep sparse sheets sparse even for distant coordinates.
            var oldCells = Map(a, true);
            var newCells = Map(b, false);
            foreach (var pos in oldCells.Keys.Union(newCells.Keys).Order())
            {
                token.ThrowIfCancellationRequested();
                var hasOld = oldCells.TryGetValue(pos, out var left);
                var hasNew = newCells.TryGetValue(pos, out var right);
                var line = lines[pos.Row];
                var col = columns[pos.Column];
                var first = hasOld ? Address((line.Old, col.Old)) : null;
                var last = hasNew ? Address((line.New, col.New)) : null;
                var address = first != null && last != null && first != last ? $"{first} → {last}" : first ?? last;
                var formula = left.Formula != null || right.Formula != null;
                if (formula) Add("  ƒx", left.Formula, right.Formula, "Formula");
                if (left.Value != null || right.Value != null)
                {
                    var typed = left.Value != null && right.Value != null && left.Type != right.Type;
                    Add(formula ? "  ⓥ" : "", typed ? $"[{left.Type}] {left.Value}" : left.Value,
                        typed ? $"[{right.Type}] {right.Value}" : right.Value, "Content");
                }
                if (left.Comment != null || right.Comment != null)
                    Add("", left.Comment, right.Comment, "Comment");
                if (left.Style != right.Style && (hasOld && hasNew || left.Value == null && right.Value == null && !formula))
                    Add("", left.Style ?? "—", right.Style ?? "—", "Format");

                void Add(string suffix, string before, string after, string kind) =>
                    rows.Add(new(name, address + suffix, before, after)
                    {
                        Line = pos.Row + 1, Column = pos.Column + 1, Kind = kind,
                        OldCellValue = left.Value, NewCellValue = right.Value,
                        OldRow = line.Old, NewRow = line.New, OldColumn = col.Old, NewColumn = col.New,
                    });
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
