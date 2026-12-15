using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SourceGit.Models;

namespace SourceGit.Views
{
    // Virtualize page pairs, keeping the printable width independent of the window.
    internal sealed class OfficeWordPages : Grid
    {
        private sealed record Pair(int First, int End, WordPage Left, WordPage Right);
        private readonly ListBox _pages = new() { Name = "OfficePages" };
        private readonly OfficeCellDetails _details;
        private readonly OfficeScrollPair _scroll;
        private readonly bool _single;
        private readonly TranslateTransform[] _pan = [new(), new()];
        private readonly CompareSplitGrid _tracks;
        private readonly Action<int> _choose;
        private OfficeRow[] _rows = [];
        private int[] _pageFor = [];
        private int _selected = -1;
        private double _leftWidth, _rightWidth;

        public OfficeWordPages(Action<int> choose, bool single = false)
        {
            _single = single;
            _scroll = new(single);
            _details = new(single) { IsVisible = false };
            _choose = choose;
            RowDefinitions = new RowDefinitions("Auto,*,Auto");
            Children.Add(_details);
            SetRow(_pages, 1);
            ScrollViewer.SetHorizontalScrollBarVisibility(_pages, ScrollBarVisibility.Disabled);
            _pages.ItemTemplate = new FuncDataTemplate<Pair>((p, _) => p == null ? new Grid() : Render(p));
            Children.Add(_pages);
            if (!single)
            {
                _tracks = CompareSplitGrid.ForList(_pages);
                _tracks.PaneResized += Resize;
                SetRow(_tracks, 1);
                Children.Add(_tracks);
            }
            SetRow(_scroll, 2);
            Children.Add(_scroll);
            _scroll.Scrolled += () =>
            {
                _pan[0].X = -_scroll.Value(0);
                if (!_single) _pan[1].X = -_scroll.Value(1);
            };
            _pages.SizeChanged += (_, _) => Resize();
            _pages.PointerWheelChanged += (_, e) =>
            {
                if (!e.KeyModifiers.HasFlag(KeyModifiers.Shift) && Math.Abs(e.Delta.X) <= Math.Abs(e.Delta.Y)) return;
                _scroll.ScrollTo(_scroll.Offset - 48 * (e.Delta.X != 0 ? e.Delta.X : e.Delta.Y));
                e.Handled = true;
            };
        }

        private double Viewport(int side) => Math.Max(1, (_single ? _pages.Bounds.Width : _tracks.ColumnDefinitions[side * 2].ActualWidth) - 24);
        private void Resize() => _scroll.Resize(_leftWidth, _rightWidth, Viewport(0), Viewport(1));

        public void SetRows(OfficeRow[] rows)
        {
            _selected = -1;
            _details.IsVisible = false;
            _rows = rows;
            _leftWidth = _rightWidth = 0;
            _pageFor = new int[rows.Length];
            var pairs = new List<Pair>();
            var fallback = new WordPage();
            for (var start = 0; start < rows.Length;)
            {
                var left = rows[start].OldLayout?.Page ?? rows[start].NewLayout?.Page ?? fallback;
                var right = rows[start].NewLayout?.Page ?? left;
                var end = start;
                double a = 0, b = 0;
                _leftWidth = Math.Max(_leftWidth, left.Width);
                _rightWidth = Math.Max(_rightWidth, right.Width);
                while (end < rows.Length)
                {
                    var row = rows[end];
                    var x = row.OldLayout;
                    var y = row.NewLayout;
                    var h1 = Estimate(row.Before, x, left, row.OldStyle);
                    var h2 = Estimate(row.After, y, right, row.NewStyle);
                    var sameRow = end > start && end - start < 128 && SameLine(rows[end - 1].OldLayout, x) && SameLine(rows[end - 1].NewLayout, y);
                    if (end > start && !sameRow && (end - start >= 128 ||
                        x != null && (x.Page != left || x.Break) || y != null && (y.Page != right || y.Break) ||
                        a + h1 > left.Height - left.Top - left.Bottom || b + h2 > right.Height - right.Top - right.Bottom))
                        break;
                    if (!sameRow) { a += h1; b += h2; }
                    if (x != null) _leftWidth = Math.Max(_leftWidth, left.Left + x.Indent + x.Width);
                    if (y != null) _rightWidth = Math.Max(_rightWidth, right.Left + y.Indent + y.Width);
                    _pageFor[end++] = pairs.Count;

                    double Estimate(string text, WordLayout layout, WordPage paper, OfficeStyle style)
                    {
                        if (row.Kind == "Picture") return 225;
                        var width = layout?.Width > 0 ? layout.Width : paper.TextWidth;
                        var size = Math.Max(16, style?.Runs?.MaxBy(r => r.Font?.Size ?? 0)?.Font?.Size ?? 0);
                        var lines = 1 + (text?.Length ?? 0) / Math.Max(1, (int)(width / size));
                        return Math.Max(layout?.Height ?? 0, lines * Math.Max(size * 1.3, layout?.Leading ?? 0) + 8);
                    }
                }
                pairs.Add(new(start, end, left, right));
                start = end;
            }
            _pages.ItemsSource = pairs;
            _scroll.ScrollTo(0);
            Resize();
        }

        private static bool SameLine(WordLayout a, WordLayout b) =>
            a is { Table: > 0 } && b != null && a.Table == b.Table && a.Row == b.Row;

        public void Select(int index)
        {
            if (index < 0 || index >= _pageFor.Length) return;
            _selected = index;
            var row = _rows[index];
            var layout = row.NewLayout ?? row.OldLayout;
            _details.IsVisible = layout?.Table > 0 && row.Kind is "Content" or "Format";
            if (_details.IsVisible)
            {
                var addresses = row.Location.Split(" → ");
                _details.ShowValues(addresses[0], addresses[^1], row.Before ?? "—", row.After ?? "—");
                var x = layout.Page.Left + layout.Indent;
                var viewport = Viewport(_single ? 0 : 1);
                if (viewport > 1 && (x < _scroll.Offset || x + layout.Width > _scroll.Offset + viewport))
                    _scroll.ScrollTo(x - Math.Max(0, viewport - layout.Width) / 2);
            }
            _pages.ScrollIntoView(_pageFor[index]);
            Dispatcher.UIThread.Post(() =>
            {
                if (_selected != index || !IsEffectivelyVisible) return;
                foreach (var block in _pages.GetVisualDescendants().OfType<Border>().Where(b => b.Tag is int))
                {
                    var active = (int)block.Tag == index;
                    block.BorderBrush = active ? Brushes.SteelBlue : Brushes.Transparent;
                    if (active) block.BringIntoView();
                }
            }, DispatcherPriority.Loaded);
        }

        private Grid Render(Pair pair)
        {
            var grid = new CompareSplitGrid { ColumnDefinitions = new ColumnDefinitions(_single ? "*" : "*,8,*"), Margin = new Thickness(0, 4) };
            for (var side = 0; side < (_single ? 1 : 2); side++)
            {
                var paper = side == 0 ? pair.Left : pair.Right;
                var body = new StackPanel { Width = paper.TextWidth, HorizontalAlignment = HorizontalAlignment.Left };
                var page = new Border
                {
                    Name = side == 0 ? "OldPaper" : "NewPaper", Background = Brushes.White,
                    Width = paper.Width, MinHeight = paper.Height, VerticalAlignment = VerticalAlignment.Top,
                    Padding = new Thickness(paper.Left, paper.Top, paper.Right, paper.Bottom), Child = body,
                    RenderTransform = _pan[side],
                };
                var viewport = new PaperViewport { Child = page, ClipToBounds = true };
                SetColumn(viewport, side * 2);
                grid.Children.Add(viewport);
                StackPanel table = null;
                WordLayout previous = null;
                for (var i = pair.First; i < pair.End; i++)
                {
                    var index = i;
                    var row = _rows[i];
                    var layout = side == 0 ? row.OldLayout : row.NewLayout;
                    var text = side == 0 ? row.Before : row.After;
                    var style = side == 0 ? row.OldStyle : row.NewStyle;
                    var block = new Border
                    {
                        Tag = index, BorderThickness = new Thickness(1),
                        BorderBrush = _selected == index ? Brushes.SteelBlue : Brushes.Transparent,
                    };
                    block.PointerPressed += (_, _) => _choose(index);
                    if (row.Kind is "Content" or "Format" or "Gap")
                    {
                        var content = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 15 };
                        OfficeAppearance.Render(content, text ?? "", style);
                        if (layout?.Leading > 0) content.LineHeight = layout.Leading;
                        if (row.Changed && style?.Fill == null)
                            content.Background = side == 0 ? Brushes.MistyRose : Brushes.Honeydew;
                        block.Child = content;
                        ToolTip.SetTip(block, row.Location);
                    }
                    else
                    {
                        var rendered = OfficeDiffView.RenderRow(row);
                        block.Child = Take(rendered, side);
                        block.SetValue(Avalonia.Controls.Documents.TextElement.ForegroundProperty, Brushes.Black);
                    }
                    if (layout is { Table: > 0 } && row.Kind is "Content" or "Format")
                    {
                        if (table == null || !SameLine(previous, layout))
                        {
                            table = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(layout.Indent, 0, 0, 0) };
                            body.Children.Add(table);
                        }
                        table.Children.Add(new Border
                        {
                            Width = layout.Width, MinHeight = layout.Height, BorderBrush = Brushes.Gray,
                            BorderThickness = new Thickness(.5), Child = block,
                        });
                    }
                    else
                    {
                        table = null;
                        block.Margin = new Thickness(layout?.Indent ?? 0, 2, layout?.Right ?? 0, 2);
                        body.Children.Add(block);
                    }
                    previous = layout;
                }
            }
            return grid;

            static Control Take(Grid rendered, int side)
            {
                var child = rendered.Children[side];
                rendered.Children.Remove(child);
                return child;
            }
        }

        private sealed class PaperViewport : Avalonia.Controls.Decorator
        {
            protected override Size MeasureOverride(Size availableSize)
            {
                Child.Measure(Size.Infinity);
                return new Size(0, Child.DesiredSize.Height);
            }

            protected override Size ArrangeOverride(Size finalSize)
            {
                Child.Arrange(new Rect(Child.DesiredSize));
                return finalSize;
            }
        }
    }
}
