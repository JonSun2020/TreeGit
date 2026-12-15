using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Templates;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using SourceGit.Models;

namespace SourceGit.Views
{
    internal sealed class OfficeDiffView : Grid
    {
        private readonly ListBox _list = new()
        {
            ItemTemplate = new FuncDataTemplate<OfficeRow>((row, _) => RenderRow(row)),
        };
        internal WrapPanel Actions { get; } = new() { Margin = new Thickness(4, 2) };
        internal TextBlock Statistics { get; } = new()
        {
            Name = "OfficeStatistics", Margin = new Thickness(8, 4),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap,
        };
        private readonly OfficeSheetGrid _grid;
        private readonly OfficeWordPages _pages;
        private readonly CompactComboBox _sheets = Selector("OfficeSheets", 90, 128);
        private readonly CompactComboBox _scope = Selector("OfficeScope", 80);
        private readonly CompactComboBox _filter = Selector("OfficeFilter", 78);

        private static CompactComboBox Selector(string name, double min, double max = double.PositiveInfinity) => new()
        {
            Name = name, MinWidth = min, MaxWidth = max, Margin = new Thickness(3, 2), Padding = new Thickness(5, 2, 2, 2),
        };
        private readonly string[] _kinds;
        private string _statistics;
        private readonly Button _previous;
        private readonly Button _next;
        private readonly bool _missingThumbnail;
        private readonly List<OfficeRow> _rows;
        private OfficeRow[] _visible = [];
        private int[] _changes = [];

        public OfficeDiffView(List<OfficeRow> rows, bool excel, bool localPair = false)
        {
            _rows = rows;
            _missingThumbnail = rows.Any(r => r.MissingThumbnail);
            var bar = Actions;
            if (localPair)
                bar.Margin = new Thickness(4, 0);
            _sheets.IsVisible = excel;
            bar.Children.Add(_sheets);
            if (excel || rows.Any(r => r.OldLayout != null || r.NewLayout != null))
            {
                Control preview;
                if (excel) preview = _grid = new OfficeSheetGrid(rows, SelectRow);
                else preview = _pages = new OfficeWordPages(SelectRow);
                var mode = Selector(excel ? "OfficeLayout" : "OfficeWordLayout", 56);
                mode.ItemsSource = new[] { App.Text(excel ? "Office.Grid" : "Office.Pages"), App.Text("Office.List") };
                mode.SelectedIndex = 0;
                bar.Children.Add(mode);
                Children.Add(preview);
                _list.IsVisible = false;
                mode.SelectionChanged += (_, _) =>
                {
                    preview.IsVisible = mode.SelectedIndex == 0;
                    _list.IsVisible = !preview.IsVisible;
                    if (_list.SelectedIndex >= 0) SelectRow(_list.SelectedIndex);
                };
            }
            _scope.ItemsSource = new[] { App.Text("Office.OnlyChanges"), App.Text("Office.Context"), App.Text("App.ShowAll") };
            _scope.SelectedIndex = localPair && !rows.Any(r => r.Changed) ? 2 : 1;
            bar.Children.Add(_scope);
            _kinds = excel ? ["All", "Content", "Formula", "Format", "Comment", "Object", "Picture"] :
                ["All", "Content", "Picture", "Format", "Comment", "Revision", "Object"];
            _filter.ItemsSource = _kinds.Select(key => App.Text("Office.Filter" + key)).ToArray();
            _filter.SelectedIndex = 0;
            bar.Children.Add(_filter);
            _previous = AddButton("TreeGit.Binary.Previous", -1);
            _next = AddButton("TreeGit.Binary.Next", 1);
            if (excel)
                bar.Children.Add(new TextBlock { [!TextBlock.TextProperty] = App.TextBinding("Office.Legend"), Margin = new Thickness(8, 5) });
            ScrollViewer.SetHorizontalScrollBarVisibility(_list, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
            Children.Add(_list);
            var tracks = CompareSplitGrid.ForList(_list);
            tracks[!IsVisibleProperty] = _list[!IsVisibleProperty];
            Children.Add(tracks);
            _sheets.ItemsSource = new[] { App.Text("Office.AllSheets") }.Concat(rows.Select(r => r.Group).Distinct()).ToArray();
            _sheets.SelectedIndex = 0;
            _sheets.ItemTemplate = new FuncDataTemplate<string>((name, _) =>
            {
                var label = new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis };
                ToolTip.SetTip(label, name);
                return label;
            });
            _sheets.SelectionChanged += (_, _) => RefreshRows();
            _scope.SelectionChanged += (_, _) => RefreshRows();
            _filter.SelectionChanged += (_, _) => RefreshRows();
            _list.SelectionChanged += (_, _) => UpdatePosition();
            RefreshRows();

            Button AddButton(string label, int direction)
            {
                var button = new Button { [!ContentControl.ContentProperty] = App.TextBinding(label),
                    Margin = new Thickness(2), Padding = new Thickness(8, 3) };
                button.Classes.Add("flat");
                button.Click += (_, _) => Move(direction);
                bar.Children.Add(button);
                return button;
            }
        }

        private void RefreshRows()
        {
            var sheet = _sheets.SelectedIndex > 0 ? _sheets.SelectedItem as string : null;
            var category = _filter.SelectedIndex <= 0 ? null : _kinds[_filter.SelectedIndex];
            var selected = _list.SelectedItem as OfficeRow;
            var source = _rows.Where(r => r.Kind != "Track" && (sheet == null || r.Group == sheet) &&
                (category == null || r.Kind == category || (category == "Format" && (r.IsHeight || r.IsWidth)) ||
                 (category == "Content" && r.Kind == "Format" && r.Before != r.After) || (_scope.SelectedIndex != 0 && r.Kind == "Content" && !r.Changed))).ToArray();
            var changes = source.Where(r => r.Changed).ToArray();
            var added = changes.Count(r => r.Before == null);
            var removed = changes.Count(r => r.After == null);
            _statistics = App.Text("Office.Stats", added, removed, changes.Length - added - removed);
            _visible = _scope.SelectedIndex switch
            {
                0 => changes,
                1 => Context(source),
                _ => source,
            };
            _changes = Enumerable.Range(0, _visible.Length).Where(i => _visible[i].Changed).ToArray();
            _grid?.SetRows(_visible);
            _pages?.SetRows(_visible);
            _list.ItemsSource = _visible;
            _previous.IsEnabled = _next.IsEnabled = _changes.Length > 0;
            if (_changes.Length > 0)
            {
                var index = Array.IndexOf(_visible, selected);
                SelectRow(index >= 0 && _visible[index].Changed ? index : _changes[0]);
            }
            UpdatePosition();
        }

        // Each Excel row may contain several cells and each Word block may carry
        // both text and pictures. Merge overlapping ranges within one sheet.
        private static OfficeRow[] Context(OfficeRow[] source)
        {
            var result = new List<OfficeRow>();
            foreach (var group in source.GroupBy(r => r.Group))
            {
                // Excel pictures occupy the sheet even when their anchor is outside
                // the changed cells' context. Keep those anchors out of navigation.
                var lines = group.Where(r => r.Changed || r.OldPicture != null || r.NewPicture != null)
                    .Select(r => r.Line).Distinct().ToArray();
                var next = 0;
                var last = -1;
                foreach (var row in group)
                {
                    while (next < lines.Length && lines[next] < row.Line - 3) next++;
                    if (next >= lines.Length || lines[next] > row.Line + 3) continue;
                    if (last >= 0 && last + 1 < row.Line)
                        result.Add(new(row.Group, "⋯", "", "") { Kind = "Gap", Line = last + 1 });
                    result.Add(row);
                    last = row.Line;
                }
            }
            return result.ToArray();
        }

        private void Move(int direction)
        {
            if (_changes.Length == 0) return;
            var i = Array.BinarySearch(_changes, _list.SelectedIndex);
            i = i >= 0 ? i + direction : ~i + (direction < 0 ? -1 : 0);
            SelectRow(_changes[(i + _changes.Length) % _changes.Length]);
        }

        private void SelectRow(int index)
        {
            _list.SelectedIndex = index;
            if (_list.IsVisible) _list.ScrollIntoView(index);
            _grid?.Select(index);
            if (_pages?.IsVisible == true) _pages.Select(index);
        }

        private void UpdatePosition()
        {
            var i = Array.BinarySearch(_changes, _list.SelectedIndex);
            Statistics.Text = _changes.Length == 0 ? App.Text("Office.NoChanges") :
                App.Text("Office.Position", i < 0 ? "–" : (i + 1).ToString(), _changes.Length) + "    " + _statistics;
            if (_missingThumbnail) Statistics.Text += "    " + App.Text("Office.ImageWarning");
        }

        internal static Grid RenderRow(OfficeRow row)
        {
            var grid = new CompareSplitGrid { ColumnDefinitions = new ColumnDefinitions("*,8,*") };
            // Avalonia clears the item before detaching its recycled presenter.
            if (row == null) return grid;
            if (row.Kind == "Gap")
            {
                var gap = new TextBlock { Text = "⋯", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center };
                SetColumnSpan(gap, 3);
                grid.Children.Add(gap);
                return grid;
            }
            var left = row.Kind == "Format" ? row.OldStyle?.Display(row.Before) ?? row.Before : row.Before;
            var right = row.Kind == "Format" ? row.NewStyle?.Display(row.After) ?? row.After : row.After;
            Add(0, left, right, "Deleted");
            Add(1, right, left, "Added");
            return grid;

            void Add(int column, string text, string other, string style)
            {
                var panel = new StackPanel { Margin = new Thickness(8, 4) };
                var location = row.Location;
                if (row.Kind == "Picture" && row.Group.Length > 0)
                {
                    var picture = column == 0 ? row.OldPicture : row.NewPicture;
                    location = picture == null ? "—" : OfficeComparison.Address((picture.Row, picture.Column));
                }
                var arrow = location.IndexOf(" → ", StringComparison.Ordinal);
                if (arrow >= 0)
                {
                    var suffix = location.IndexOf("  ", arrow + 3, StringComparison.Ordinal);
                    location = column == 0 ? location[..arrow] + (suffix < 0 ? "" : location[suffix..]) : location[(arrow + 3)..];
                }
                if (row.IsHeight) location = App.Text("Office.RowLabel", location) + "  ·  " + App.Text("Office." + row.Kind);
                if (row.IsWidth) location += "  ·  " + App.Text("Office." + row.Kind);
                if (row.Group.Length > 0) location = row.Group + "  ·  " + location;
                if (row.Kind is "Picture" or "Comment" or "Revision" or "Object") location += "  ·  " + App.Text("Office.Filter" + row.Kind);
                var mark = !row.Changed || text == null ? "" : column == 0 ? "−  " : "+  ";
                panel.Children.Add(new TextBlock { Text = mark + location, Opacity = 0.8, FontSize = 11, TextWrapping = TextWrapping.Wrap });
                var content = new TextBlock { TextWrapping = TextWrapping.Wrap };
                panel.Children.Add(content);
                var cell = new Border { Child = panel, Margin = new Thickness(1) };
                if (row.Kind == "Format")
                {
                    cell.Bind(Border.BackgroundProperty, new DynamicResourceExtension($"Brush.Diff.{style}BG"));
                    OfficeAppearance.Render(content, text ?? "", column == 0 ? row.OldStyle : row.NewStyle);
                }
                else if (text == null) content.Text = "—";
                else if (row.Kind == "Picture")
                {
                    var bytes = column == 0 ? row.OldImage : row.NewImage;
                    if (row.Changed) cell.Bind(Border.BackgroundProperty, new DynamicResourceExtension($"Brush.Diff.{style}BG"));
                    content.Text = (bytes == null ? App.Text("Office.NoThumbnail") + " · " : "") +
                        (row.Group.Length > 0 ? text : "SHA-256  " + text[..12]);
                    if (bytes != null)
                    {
                        var image = new Image { MaxHeight = 180, Stretch = Stretch.Uniform };
                        image.AttachedToVisualTree += (_, _) =>
                        {
                            using var stream = new System.IO.MemoryStream(bytes, false);
                            image.Source = new Avalonia.Media.Imaging.Bitmap(stream);
                        };
                        image.DetachedFromVisualTree += (_, _) =>
                        {
                            (image.Source as IDisposable)?.Dispose();
                            image.Source = null;
                        };
                        panel.Children.Add(image);
                    }
                }
                else if (!row.Changed) content.Text = text;
                else
                {
                    cell.Bind(Border.BackgroundProperty, new DynamicResourceExtension($"Brush.Diff.{style}BG"));
                    var (start, end) = ChangedSpan(text, other ?? "");
                    content.Inlines.Add(new Run(text[..start]));
                    var highlight = new Run(text[start..end]) { FontWeight = FontWeight.Bold };
                    highlight.Bind(TextElement.BackgroundProperty, new DynamicResourceExtension($"Brush.Diff.{style}Highlight"));
                    content.Inlines.Add(highlight);
                    content.Inlines.Add(new Run(text[end..]));
                }
                SetColumn(cell, column * 2);
                grid.Children.Add(cell);
            }
        }

        // Keep surrogate pairs intact at both edges of the changed run.
        internal static (int, int) ChangedSpan(string text, string other)
        {
            var start = 0;
            var end = text.Length;
            var j = other.Length;
            while (start < Math.Min(end, j) && text[start] == other[start]) start++;
            if (start > 0 && char.IsHighSurrogate(text[start - 1])) start--;
            while (end > start && j > start && text[end - 1] == other[j - 1]) { end--; j--; }
            if (end < text.Length && char.IsLowSurrogate(text[end])) end++;
            return (start, end);
        }
    }
}
