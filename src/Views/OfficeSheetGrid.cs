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
    internal sealed partial class OfficeSheetGrid : Grid
    {
        private const double Header = 25;
        private const double Gutter = 64;
        private const double Split = 8;
        private readonly ScrollBar _vertical = new() { Orientation = Orientation.Vertical, SmallChange = 1 };
        private readonly OfficeScrollPair _horizontal;
        private readonly bool _single;
        private readonly Dictionary<string, OfficeRow[]> _columns;
        private readonly List<(int Start, bool Header)> _lines = [];
        private readonly Dictionary<(int Line, int Column), int> _cells = [];
        private readonly Action<int> _choose;
        private readonly CanvasPane _canvas;
        private readonly OfficeCellDetails _details;
        private OfficeRow[] _items = [];
        private int[] _lineFor = [];
        private int _selected = -1;
        private readonly Dictionary<string, double[][]> _edges = [];
        private double[][] _rows = [ [0], [0], [0] ];
        private readonly CompareSplitGrid _tracks;
        private double _leftWidth, _rightWidth;
        private double DividerX => _single ? _canvas.Bounds.Width : _tracks.ColumnDefinitions[0].ActualWidth;
        private double PaneWidth(int side) => Math.Max(1, (side == 0 ? DividerX : _canvas.Bounds.Width - DividerX - Split)
            - (_vertical.IsVisible ? 14 : 0));
        private double Page => Math.Max(1, _canvas.Bounds.Height - Header);
        private double Across(int side) => Math.Max(1, PaneWidth(side) - Gutter);

        // The first two arrays are native pixel positions. The third is the shared
        // track. Match the leading row/column and its fractional offset on both sides.
        private static double[][] Positions(int count, Func<int, bool, double> size)
        {
            double[][] result = [new double[count + 1], new double[count + 1], new double[count + 1]];
            for (var i = 0; i < count; i++)
            {
                var a = size(i, true);
                var b = size(i, false);
                result[0][i + 1] = result[0][i] + a;
                result[1][i + 1] = result[1][i] + b;
                result[2][i + 1] = result[2][i] + Math.Max(a, b);
            }
            return result;
        }

        private static int Locate(double[] edges, double pixel)
        {
            var index = Array.BinarySearch(edges, pixel);
            return index < 0 ? ~index - 1 : index;
        }

        private static double Map(double[][] axis, int side, double offset, double viewport)
        {
            var track = axis[2];
            var edges = axis[side];
            var i = Math.Clamp(Locate(track, offset), 0, track.Length - 1);
            var pos = edges[i];
            if (i + 1 < track.Length)
                pos += (offset - track[i]) * (edges[i + 1] - edges[i]) / (track[i + 1] - track[i]);
            return Math.Clamp(pos, 0, Math.Max(0, edges[^1] - viewport));
        }

        public OfficeSheetGrid(List<OfficeRow> rows, Action<int> choose, bool single = false)
        {
            _single = single;
            _pictureTracks = rows.Where(r => r.Kind == "Track").ToLookup(r => r.Group);
            DetachedFromVisualTree += (_, _) => ReleaseImages();
            _horizontal = new(single);
            _details = new(single);
            Name = "OfficeSheetGrid";
            _choose = choose;
            _columns = rows.GroupBy(r => r.Group).ToDictionary(g => g.Key,
                g => g.Where(r => r.Column > 0).DistinctBy(r => r.Column).OrderBy(r => r.Column).ToArray());
            _tracks = new CompareSplitGrid { ColumnDefinitions = new ColumnDefinitions(single ? "*" : "*,8,*"), Divider = !single };
            _tracks.PaneResized += Resize;
            RowDefinitions = new RowDefinitions("Auto,*,Auto");
            foreach (var (name, cols) in _columns)
                _edges[name] = Positions(cols.Length, (i, old) => Math.Max(1, old ? cols[i].OldWidth : cols[i].NewWidth));
            Children.Add(_details);
            _canvas = new CanvasPane(this) { ClipToBounds = true, Focusable = true };
            SetRow(_canvas, 1);
            Children.Add(_canvas);
            _vertical.Name = "RightVertical";
            _vertical.Width = 14;
            _vertical.HorizontalAlignment = HorizontalAlignment.Right;
            if (!single)
            {
                _tracks.Children.Add(CompareSplitGrid.Mirror(_vertical));
                SetColumn(_vertical, 2);
            }
            _tracks.Children.Add(_vertical);
            SetRow(_tracks, 1);
            Children.Add(_tracks);
            SetRow(_horizontal, 2);
            Children.Add(_horizontal);
            _vertical.PropertyChanged += OnScroll;
            _horizontal.Scrolled += () => _canvas.InvalidateVisual();
            _canvas.SizeChanged += (_, _) => Resize();
            _canvas.PointerWheelChanged += (_, e) =>
            {
                if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) || Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y))
                    _horizontal.ScrollTo(_horizontal.Offset - 48 * (e.Delta.X != 0 ? e.Delta.X : e.Delta.Y));
                else Step(_vertical, -e.Delta.Y * 60);
                e.Handled = true;
            };
            _canvas.KeyDown += (_, e) =>
            {
                switch (e.Key)
                {
                    case Key.Left: _horizontal.ScrollTo(_horizontal.Offset - 48); break;
                    case Key.Right: _horizontal.ScrollTo(_horizontal.Offset + 48); break;
                    case Key.Up: Step(_vertical, -20); break;
                    case Key.Down: Step(_vertical, 20); break;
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
                var side = !_single && p.X >= DividerX + Split ? 1 : 0;
                var x = p.X - (side == 1 ? DividerX + Split : 0);
                if (p.Y < Header || x < 0 || x >= PaneWidth(side)) return;
                foreach (var picture in _pictures[side].AsEnumerable().Reverse())
                {
                    if (x < Gutter || !PictureBounds(picture, side).Contains(new Point(x, p.Y))) continue;
                    _choose(picture.Index);
                    return;
                }
                var n = Locate(_rows[side], p.Y - Header + Map(_rows, side, _vertical.Value, Page));
                if (n < 0 || n >= _lines.Count || _lines[n].Header) return;
                if (x < Gutter)
                {
                    if (_cells.TryGetValue((n, 0), out var heightIndex) && _items[heightIndex].IsHeight)
                        _choose(heightIndex);
                    return;
                }
                var axis = _edges[_items[_lines[n].Start].Group];
                var col = Locate(axis[side], x - Gutter + Math.Min(_horizontal.Value(side), Math.Max(0, axis[side][^1] - Across(side)))) + 1;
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
            var order = WithPictureTracks(ref items);
            _items = items;
            _lineFor = new int[items.Length];
            _lines.Clear();
            _cells.Clear();
            _leftWidth = _rightWidth = 0;
            _selected = -1;
            _details.ShowValues("", "", "", "");
            OfficeRow last = null;
            foreach (var i in order)
            {
                var row = items[i];
                var sheetStart = row.Group != last?.Group;
                if (sheetStart)
                {
                    _leftWidth = Math.Max(_leftWidth, _edges[row.Group][0][^1]);
                    _rightWidth = Math.Max(_rightWidth, _edges[row.Group][1][^1]);
                    if (last != null) _lines.Add((i, true));
                }
                if (sheetStart || row.Column == 0 || row.Line != last.Line || last.Kind == "Gap") _lines.Add((i, false));
                last = row;
                var line = _lineFor[i] = _lines.Count - 1;
                if (row.Kind is "Picture" or "Track") continue;
                var key = (line, row.Column);
                if (!_cells.TryGetValue(key, out var previous) || _items[previous].IsWidth || (!_items[previous].Changed && row.Changed && !row.IsWidth))
                    _cells[key] = i;
            }
            _rows = Positions(_lines.Count, (i, old) =>
            {
                var (start, header) = _lines[i];
                var row = items[start];
                return header || row.Column == 0 && !row.IsHeight ? Header : Math.Max(1, old ? row.OldHeight : row.NewHeight);
            });
            PositionPictures();
            _vertical.Value = 0;
            _horizontal.ScrollTo(0);
            Resize();
        }

        private void Resize()
        {
            _vertical.Maximum = Math.Max(0, _rows[2][^1] - Page);
            _vertical.ViewportSize = _vertical.LargeChange = Page;
            _vertical.IsVisible = _vertical.Maximum > 0;
            _horizontal.Resize(_leftWidth, _rightWidth, Across(0), Across(1));
            if (_selected >= 0) Reveal(_selected);
            _canvas.InvalidateVisual();
        }

        private void Reveal(int index)
        {
            // Selection can arrive before the first layout pass. Resize will reveal it once measured.
            if (_canvas.Bounds.Width <= Gutter * 2 + Split || _canvas.Bounds.Height <= Header ||
                (!_single && (DividerX <= Gutter || _canvas.Bounds.Width - DividerX - Split <= Gutter))) return;
            var row = _items[index];
            if (row.Kind == "Picture")
            {
                RevealPicture(index);
                return;
            }
            var line = _lineFor[index];
            var y = _rows[2];
            if (y[line] < _vertical.Value || y[line + 1] > _vertical.Value + Page)
                _vertical.Value = Math.Clamp(y[line] - Page / 3, 0, _vertical.Maximum);
            if (row.Column <= 0) return;
            for (var side = 0; side < (_single ? 1 : 2); side++)
            {
                var x = _edges[row.Group][side];
                var across = Across(side);
                if (x[row.Column - 1] < _horizontal.Value(side) || x[row.Column] > _horizontal.Value(side) + across)
                    _horizontal.ScrollTo(x[row.Column - 1] - Math.Max(0, across - (x[row.Column] - x[row.Column - 1])) / 2);
            }
        }

        public void Select(int index)
        {
            if (index < 0 || index >= _items.Length) return;
            _selected = index;
            var row = _items[index];
            Reveal(index);
            _details.ShowValues(Address(true), Address(false), Detail(true), Detail(false));
            _canvas.InvalidateVisual();

            string Detail(bool old)
            {
                if (row.Kind == "Picture")
                {
                    var picture = old ? row.OldPicture : row.NewPicture;
                    if (picture == null) return "—";
                    var label = App.Text(picture.Bytes == null ? "Office.NoThumbnail" : "Office.FilterPicture");
                    return label + "  " + picture.Description;
                }
                if (row.IsHeight || row.IsWidth) return App.Text("Office." + row.Kind) + "  " + (old ? row.Before : row.After);
                var value = Value(row, old) ?? "—";
                var saved = old ? row.OldCellValue : row.NewCellValue;
                if (row.Kind == "Comment" && saved != null) value = saved + "   ·   " + value;
                if (row.Kind == "Formula" && saved != null) value += "     ⓥ " + saved;
                return value;
            }
            string Address(bool old)
            {
                if (row.Kind == "Picture") return row.Group;
                var col = old ? row.OldColumn : row.NewColumn;
                var number = old ? row.OldRow : row.NewRow;
                var address = row.IsHeight ? App.Text("Office.RowLabel", number) :
                    row.IsWidth ? App.Text("Office.ColumnLabel", Letter(col)) :
                    col > 0 && number > 0 ? Letter(col) + number : "—";
                return $"{row.Group}   ·   {address}";
            }
        }

        private static string Value(OfficeRow item, bool old)
        {
            var value = old ? item.Before : item.After;
            if (item.Kind is "Format" or "Content") return (old ? item.OldStyle : item.NewStyle)?.Display(value) ?? value ?? "";
            if (value == null) return null;
            return item.Kind switch
            {
                "Formula" => "=" + value,
                "Comment" or "Object" => App.Text("Office.Filter" + item.Kind) + " · " + value,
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
            var height = Header;
            dc.FillRectangle(background, new Rect(_canvas.Bounds.Size));
            if (_lines.Count == 0) return;
            var current = _selected >= 0 ? _items[_selected] : null;
            for (var side = 0; side < (_single ? 1 : 2); side++)
            {
                var old = side == 0;
                var half = PaneWidth(side);
                var across = Across(side);
                var offset = old ? 0 : DividerX + Split;
                var change = Brush(old ? "Diff.DeletedBG" : "Diff.AddedBG", old ? Brushes.MistyRose : Brushes.Honeydew);
                var focus = new Pen(old ? Brushes.IndianRed : Brushes.SeaGreen, 2);
                using var clip = dc.PushClip(new Rect(offset, 0, half, _canvas.Bounds.Height));
                var yOffset = Map(_rows, side, _vertical.Value, Page);
                var positions = _rows[side];
                var top = Locate(positions, yOffset);
                for (var n = top - 1; n < _lines.Count; n++)
                {
                    var fixedHeader = n < top;
                    var (start, header) = _lines[Math.Max(n, top)];
                    var row = _items[start];
                    var y = fixedHeader ? 0 : Header + positions[n] - yOffset;
                    if (y >= _canvas.Bounds.Height) break;
                    height = fixedHeader ? Header : positions[n + 1] - positions[n];
                    var cols = _columns[row.Group];
                    var axes = _edges[row.Group];
                    var edges = axes[side];
                    var scroll = Math.Min(_horizontal.Value(side), Math.Max(0, edges[^1] - across));
                    if (n == top && header) continue;
                    using var lineClip = dc.PushClip(new Rect(offset, fixedHeader ? 0 : Header, half, _canvas.Bounds.Height));
                    if (!fixedHeader && !header && row.Column == 0 && !row.IsHeight)
                    {
                        Cell(offset, y, half, row.Kind == "Gap" ? "⋯" : Value(row, old) ?? "—", heading, muted, true, true);
                        continue;
                    }
                    var lineNumber = old ? row.OldRow : row.NewRow;
                    var onLine = _selected >= 0 && _lineFor[_selected] == n;
                    if (fixedHeader || header) Cell(offset, y, Gutter, row.Group, heading, muted, true, true);
                    else if (row.IsHeight)
                    {
                        Cell(offset, y, Gutter, "↕ " + lineNumber, change, foreground, true, true);
                        dc.DrawRectangle(null, focus, new Rect(offset + 1, y + 1, Gutter - 2, Math.Max(1, height - 2)));
                    }
                    else Cell(offset, y, Gutter, lineNumber == 0 ? "—" : lineNumber.ToString(),
                        onLine ? selected : heading, onLine ? selectedText : muted, true, true);
                    using var dataClip = dc.PushClip(new Rect(offset + Gutter, 0, across, _canvas.Bounds.Height));
                    for (var c = Locate(edges, scroll); c < cols.Length && edges[c] < scroll + across; c++)
                    {
                        var x = offset + Gutter + edges[c] - scroll;
                        var pitch = edges[c + 1] - edges[c];
                        var col = c + 1;
                        if (fixedHeader || header)
                        {
                            var number = old ? cols[c].OldColumn : cols[c].NewColumn;
                            var chosen = current?.Group == row.Group && current.Column == col;
                            Cell(x, y, pitch, number == 0 ? "—" : Letter(number), chosen ? selected : heading,
                                chosen ? selectedText : muted, true, true);
                            continue;
                        }
                        var active = onLine && current.Kind != "Picture" && current.Column == col;
                        var item = active ? current : _cells.TryGetValue((n, col), out var index) ? _items[index] : null;
                        var value = item == null ? null : item.IsWidth ? old ? item.OldCellValue : item.NewCellValue : Value(item, old);
                        if (item?.Kind == "Comment")
                        {
                            var saved = old ? item.OldCellValue : item.NewCellValue;
                            value = saved == null ? App.Text("Office.Filter" + item.Kind) : saved + "  ◢";
                        }
                        var padding = lineNumber == 0 || col <= cols.Length && (old ? cols[col - 1].OldColumn : cols[col - 1].NewColumn) == 0;
                        var changed = item?.Changed == true && value != null;
                        var styled = item?.Kind == "Format";
                        var appearance = item?.Kind is "Format" or "Content" ? old ? item.OldStyle : item.NewStyle : null;
                        Cell(x, y, pitch, value ?? "", styled ? Brushes.White : changed ? change : padding ? heading : background,
                            styled ? Brushes.Black : foreground, changed && !styled, false, appearance);
                        if (styled && !active) dc.DrawLine(focus, new Point(x + 2, y + 2), new Point(x + 2, y + Math.Max(0, height - 2)));
                        if (active) dc.DrawRectangle(null, focus, new Rect(x + 1, y + 1, Math.Max(1, pitch - 2), Math.Max(0, height - 2)));
                    }
                    if (!fixedHeader && !header && row.IsHeight)
                    {
                        var pen = onLine && current.IsHeight ? focus : new Pen(change, 1);
                        dc.DrawLine(pen, new Point(offset + Gutter, y + 1), new Point(offset + half, y + 1));
                        dc.DrawLine(pen, new Point(offset + Gutter, y + height - 1), new Point(offset + half, y + height - 1));
                    }
                }
                DrawPictures(dc, side, offset, across, focus, heading, foreground);
            }

            void Cell(double x, double y, double width, string value, IBrush fill, IBrush ink, bool strong, bool center, OfficeStyle style = null)
            {
                var font = style?.Font;
                if (OfficeAppearance.Brush(style?.Fill) is { } paper)
                {
                    fill = paper;
                    ink = Brushes.Black;
                }
                ink = OfficeAppearance.Brush(font?.Color) ?? ink;
                dc.DrawRectangle(fill, border, new Rect(x + .5, y + .5, width, height));
                if (style?.Edges.Length > 0)
                {
                    var pen = new Pen(ink, 1.5);
                    var area = new Rect(x + 1, y + 1, width - 1, height - 1);
                    if (style.Edges.Contains('l')) dc.DrawLine(pen, area.TopLeft, area.BottomLeft);
                    if (style.Edges.Contains('r')) dc.DrawLine(pen, area.TopRight, area.BottomRight);
                    if (style.Edges.Contains('t')) dc.DrawLine(pen, area.TopLeft, area.TopRight);
                    if (style.Edges.Contains('b')) dc.DrawLine(pen, area.BottomLeft, area.BottomRight);
                }
                if (value.Length == 0 || width <= 6) return;
                using var clip = dc.PushClip(new Rect(x + 1, y + 1, width - 1, height - 1));
                var text = new FormattedText(value.ReplaceLineEndings(" "), CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight, font != null ? OfficeAppearance.Face(font) : strong ? bold : normal,
                    font?.Size > 0 ? Math.Min(22, font.Size) : 13, ink)
                {
                    MaxTextWidth = width - 6, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis,
                    TextAlignment = center ? TextAlignment.Center : OfficeAppearance.Align(style,
                        double.TryParse(value.TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out _) ? TextAlignment.Right : TextAlignment.Left),
                };
                if (OfficeAppearance.Decorations(font) is { } lines) text.SetTextDecorations(lines);
                dc.DrawText(text, new Point(x + 3, y + (height - text.Height) / 2));
            }
        }
    }
}
