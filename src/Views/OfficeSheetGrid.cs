using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

using SourceGit.Models;

namespace SourceGit.Views
{
    // The panes share both scroll offsets. Only draw the visible slice of the
    // sparse matrix, including padding for inserted or deleted rows and columns.
    internal sealed class OfficeSheetGrid : Grid
    {
        private const double HeightPerRow = 30;
        private const double Gutter = 64;
        private const double Split = 8;
        private readonly ScrollBar _vertical = new() { Orientation = Orientation.Vertical, SmallChange = 1 };
        private readonly ScrollBar _horizontal = new() { Orientation = Orientation.Horizontal, SmallChange = 1 };
        private readonly Dictionary<string, OfficeRow[]> _columns;
        private readonly List<(int Start, bool Header)> _lines = [];
        private readonly Dictionary<(int Line, int Column), int> _cells = [];
        private readonly Action<int> _choose;
        private readonly CanvasPane _canvas;
        private readonly TextBlock[] _values = [new(), new()];
        private OfficeRow[] _items = [];
        private int[] _lineFor = [];
        private int _selected = -1;
        private int _width;
        private double Half => Math.Max(1, (_canvas.Bounds.Width - Split) / 2);
        private int Page => Math.Max(1, (int)(_canvas.Bounds.Height / HeightPerRow) - 1);
        private int Across => Math.Clamp((int)((Half - Gutter) / 88), 1, Math.Max(2, _width));
        private double Pitch => Math.Max(1, (Half - Gutter) / Across);
        private int Top => (int)_vertical.Value;
        private int Left => (int)_horizontal.Value;

        public OfficeSheetGrid(List<OfficeRow> rows, Action<int> choose)
        {
            Name = "OfficeSheetGrid";
            _choose = choose;
            _columns = rows.GroupBy(r => r.Group).ToDictionary(g => g.Key,
                g => g.Where(r => r.Column > 0).DistinctBy(r => r.Column).OrderBy(r => r.Column).ToArray());
            ColumnDefinitions = new ColumnDefinitions("*,Auto");
            RowDefinitions = new RowDefinitions("Auto,*,Auto");
            var detail = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
            for (var i = 0; i < 2; i++)
            {
                var label = _values[i];
                label.Margin = new Thickness(9, 4);
                label.TextTrimming = TextTrimming.CharacterEllipsis;
                SetColumn(label, i);
                detail.Children.Add(label);
            }
            Children.Add(detail);
            _canvas = new CanvasPane(this) { ClipToBounds = true, Focusable = true };
            SetRow(_canvas, 1);
            Children.Add(_canvas);
            SetRow(_vertical, 1);
            SetColumn(_vertical, 1);
            Children.Add(_vertical);
            SetRow(_horizontal, 2);
            Children.Add(_horizontal);
            _vertical.PropertyChanged += OnScroll;
            _horizontal.PropertyChanged += OnScroll;
            _canvas.SizeChanged += (_, _) => Resize();
            _canvas.PointerWheelChanged += (_, e) =>
            {
                if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) || Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y))
                    Step(_horizontal, -(e.Delta.X != 0 ? e.Delta.X : e.Delta.Y));
                else Step(_vertical, -e.Delta.Y * 3);
                e.Handled = true;
            };
            _canvas.KeyDown += (_, e) =>
            {
                switch (e.Key)
                {
                    case Key.Left: Step(_horizontal, -1); break;
                    case Key.Right: Step(_horizontal, 1); break;
                    case Key.Up: Step(_vertical, -1); break;
                    case Key.Down: Step(_vertical, 1); break;
                    case Key.PageUp: Step(_vertical, -Page); break;
                    case Key.PageDown: Step(_vertical, Page); break;
                    default: return;
                }
                e.Handled = true;
            };
            _canvas.PointerPressed += (_, e) =>
            {
                _canvas.Focus();
                var p = e.GetPosition(_canvas);
                var n = Top + (int)(p.Y / HeightPerRow) - 1;
                var x = p.X >= Half + Split ? p.X - Half - Split : p.X;
                if (n < 0 || n >= _lines.Count || x < Gutter || x >= Half) return;
                var col = Left + (int)((x - Gutter) / Pitch) + 1;
                if (!_cells.TryGetValue((n, col), out var index)) return;
                // A cell can have independent formula, cached-value and formatting differences.
                if (_selected >= 0 && _lineFor[_selected] == n && _items[_selected].Column == col)
                {
                    var next = _selected + 1;
                    if (next < _items.Length && _lineFor[next] == n && _items[next].Column == col)
                        index = next;
                    else
                        while (index > 0 && _lineFor[index - 1] == n && _items[index - 1].Column == col) index--;
                }
                _choose(index);
            };
        }

        private static void Step(ScrollBar bar, double delta) =>
            bar.Value = Math.Clamp(bar.Value + delta, 0, bar.Maximum);

        private void OnScroll(object sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == RangeBase.ValueProperty) _canvas.InvalidateVisual();
        }

        public void SetRows(OfficeRow[] items)
        {
            _items = items;
            _lineFor = new int[items.Length];
            _lines.Clear();
            _cells.Clear();
            _width = 0;
            _selected = -1;
            foreach (var label in _values)
            {
                label.Text = "";
                ToolTip.SetTip(label, null);
            }
            for (var i = 0; i < items.Length; i++)
            {
                var row = items[i];
                var sheetStart = i == 0 || row.Group != items[i - 1].Group;
                if (sheetStart)
                {
                    _width = Math.Max(_width, _columns[row.Group].Length);
                    if (i > 0) _lines.Add((i, true));
                }
                if (sheetStart || row.Column == 0 || row.Line != items[i - 1].Line) _lines.Add((i, false));
                var line = _lineFor[i] = _lines.Count - 1;
                var key = (line, row.Column);
                if (!_cells.TryGetValue(key, out var previous) || (!_items[previous].Changed && row.Changed))
                    _cells[key] = i;
            }
            _vertical.Value = _horizontal.Value = 0;
            Resize();
        }

        private void Resize()
        {
            Limit(_vertical, _lines.Count, Page);
            Limit(_horizontal, _width, Across);
            if (_selected >= 0) Select(_selected);
            _canvas.InvalidateVisual();

            static void Limit(ScrollBar scrollbar, int count, int page)
            {
                scrollbar.Maximum = Math.Max(0, count - page);
                scrollbar.ViewportSize = scrollbar.LargeChange = page;
                scrollbar.IsVisible = count > page;
            }
        }

        public void Select(int index)
        {
            if (index < 0 || index >= _items.Length) return;
            _selected = index;
            var row = _items[index];
            var line = _lineFor[index];
            if (line < Top || line >= Top + Page)
                _vertical.Value = Math.Clamp(line - Page / 2, 0, _vertical.Maximum);
            if (row.Column > 0 && (row.Column <= Left || row.Column > Left + Across))
                _horizontal.Value = Math.Clamp(row.Column - 1 - Across / 2, 0, _horizontal.Maximum);
            for (var i = 0; i < 2; i++)
            {
                var old = i == 0;
                var value = Value(row, old) ?? "—";
                var saved = old ? row.OldCellValue : row.NewCellValue;
                if ((row.Kind is "Format" or "Comment") && saved != null) value = saved + "   ·   " + value;
                if (row.Kind == "Formula" && saved != null) value += "     ⓥ " + saved;
                var col = old ? row.OldColumn : row.NewColumn;
                var number = old ? row.OldRow : row.NewRow;
                var address = col > 0 && number > 0 ? Letter(col) + number : "—";
                var label = _values[i];
                label.Text = $"{row.Group}   ·   {address}     {value}";
                ToolTip.SetTip(label, value);
            }
            _canvas.InvalidateVisual();
        }

        private static string Value(OfficeRow item, bool old)
        {
            var value = old ? item.Before : item.After;
            if (value == null) return null;
            return item.Kind switch
            {
                "Formula" => "=" + value,
                "Comment" or "Object" => App.Text("Office.Filter" + item.Kind) + " · " + value,
                "Format" => App.Text("Office.FilterFormat") + " · " + OfficeDiffView.FormatLabel(value),
                _ => value,
            };
        }

        private static string Letter(int col)
        {
            var result = "";
            for (; col > 0; col /= 26) result = (char)('A' + --col % 26) + result;
            return result;
        }

        private sealed class CanvasPane(OfficeSheetGrid owner) : Control
        {
            static CanvasPane() => AffectsRender<CanvasPane>(ThemeVariantScope.ActualThemeVariantProperty);
            public override void Render(DrawingContext context) => owner.Draw(context);
        }

        private void Draw(DrawingContext dc)
        {
            IBrush Brush(string name, IBrush fallback) => this.FindResource("Brush." + name) as IBrush ?? fallback;
            var background = Brush("Contents", Brushes.White);
            var heading = Brush("SubPanel", Brushes.WhiteSmoke);
            var foreground = Brush("FG1", Brushes.Black);
            var muted = Brush("FG2", Brushes.Gray);
            var selected = Brush("TreeGit.Selection", Brushes.LightGreen);
            var selectedText = Brush("TreeGit.SelectionForeground", Brushes.DarkGreen);
            var border = new Pen(Brush("Border1", Brushes.LightGray), 1);
            var normal = new Typeface(FontFamily.Default);
            var bold = new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold);
            var half = Half;
            var pitch = Pitch;
            var count = Across;
            var top = Top;
            var left = Left;
            dc.FillRectangle(background, new Rect(_canvas.Bounds.Size));
            if (top >= _lines.Count) return;
            var current = _selected >= 0 ? _items[_selected] : null;
            for (var side = 0; side < 2; side++)
            {
                var old = side == 0;
                var offset = old ? 0 : half + Split;
                var change = Brush(old ? "Diff.DeletedBG" : "Diff.AddedBG", old ? Brushes.MistyRose : Brushes.Honeydew);
                var focus = new Pen(old ? Brushes.IndianRed : Brushes.SeaGreen, 2);
                using var clip = dc.PushClip(new Rect(offset, 0, half, _canvas.Bounds.Height));
                for (var n = top - 1; n < Math.Min(_lines.Count, top + Page + 1); n++)
                {
                    var (start, header) = _lines[Math.Max(n, top)];
                    var row = _items[start];
                    var y = (n - top + 1) * HeightPerRow;
                    var cols = _columns[row.Group];
                    if (n == top && header) continue;
                    if (n < top || header)
                    {
                        Cell(offset, y, Gutter, row.Group, heading, muted, true, true);
                        for (var c = 0; c < count; c++)
                        {
                            var col = left + c < cols.Length ? cols[left + c] : null;
                            var number = col == null ? 0 : old ? col.OldColumn : col.NewColumn;
                            var active = current?.Group == row.Group && current.Column == left + c + 1;
                            var label = col == null ? "" : number == 0 ? "—" : Letter(number);
                            Cell(offset + Gutter + pitch * c, y, pitch, label, active ? selected : heading,
                                active ? selectedText : muted, true, true);
                        }
                        continue;
                    }
                    if (row.Column == 0)
                    {
                        Cell(offset, y, half, row.Kind == "Gap" ? "⋯" : Value(row, old) ?? "—", heading, muted, true, true);
                        continue;
                    }
                    var lineNumber = old ? row.OldRow : row.NewRow;
                    var onLine = _selected >= 0 && _lineFor[_selected] == n;
                    Cell(offset, y, Gutter, lineNumber == 0 ? "—" : lineNumber.ToString(),
                        onLine ? selected : heading, onLine ? selectedText : muted, true, true);
                    for (var c = 0; c < count; c++)
                    {
                        var col = left + c + 1;
                        var active = onLine && current.Column == col;
                        var item = active ? current : _cells.TryGetValue((n, col), out var index) ? _items[index] : null;
                        var value = item == null ? null : Value(item, old);
                        if (item?.Kind is "Format" or "Comment")
                        {
                            var saved = old ? item.OldCellValue : item.NewCellValue;
                            value = saved == null ? App.Text("Office.Filter" + item.Kind) : saved + "  ◢";
                        }
                        var padding = lineNumber == 0 || col <= cols.Length && (old ? cols[col - 1].OldColumn : cols[col - 1].NewColumn) == 0;
                        var changed = item?.Changed == true && value != null;
                        var x = offset + Gutter + pitch * c;
                        Cell(x, y, pitch, value ?? "", changed ? change : padding ? heading : background, foreground, changed, false);
                        if (active) dc.DrawRectangle(null, focus, new Rect(x + 1, y + 1, Math.Max(1, pitch - 2), HeightPerRow - 2));
                    }
                }
            }

            void Cell(double x, double y, double width, string value, IBrush fill, IBrush ink, bool strong, bool center)
            {
                dc.DrawRectangle(fill, border, new Rect(x + .5, y + .5, width, HeightPerRow));
                if (value.Length == 0 || width <= 12) return;
                var text = new FormattedText(value.ReplaceLineEndings(" "), CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight, strong ? bold : normal, 13, ink)
                {
                    MaxTextWidth = width - 12, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis,
                    TextAlignment = center ? TextAlignment.Center :
                        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _) ? TextAlignment.Right : TextAlignment.Left,
                };
                dc.DrawText(text, new Point(x + 6, y + (HeightPerRow - text.Height) / 2));
            }
        }
    }
}
