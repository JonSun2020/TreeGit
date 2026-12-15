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
        private readonly OfficeSheetGrid _grid;
        private readonly ComboBox _sheets = new() { Name = "OfficeSheets", MaxWidth = 200, Margin = new Thickness(4) };
        private readonly ComboBox _scope = new() { Name = "OfficeScope", Margin = new Thickness(4) };
        private readonly ComboBox _filter = new() { Name = "OfficeFilter", Margin = new Thickness(4) };
        private readonly string[] _kinds;
        private string _statistics;
        private readonly TextBlock _count = new() { Margin = new Thickness(8, 4), TextWrapping = TextWrapping.Wrap };
        private readonly Button _previous;
        private readonly Button _next;
        private readonly List<OfficeRow> _rows;
        private OfficeRow[] _visible = [];
        private int[] _changes = [];

        public OfficeDiffView(List<OfficeRow> rows, bool excel)
        {
            _rows = rows;
            RowDefinitions = new RowDefinitions("Auto,Auto,*");
            var bar = new WrapPanel { Margin = new Thickness(4, 2) };
            _sheets.IsVisible = excel;
            bar.Children.Add(_sheets);
            if (excel)
            {
                _grid = new OfficeSheetGrid(rows, SelectRow);
                var mode = new ComboBox
                {
                    Name = "OfficeLayout", Margin = new Thickness(4),
                    ItemsSource = new[] { App.Text("Office.Grid"), App.Text("Office.List") }, SelectedIndex = 0,
                };
                bar.Children.Add(mode);
                SetRow(_grid, 2);
                Children.Add(_grid);
                _list.IsVisible = false;
                mode.SelectionChanged += (_, _) =>
                {
                    _grid.IsVisible = mode.SelectedIndex == 0;
                    _list.IsVisible = !_grid.IsVisible;
                    if (_list.SelectedIndex >= 0) SelectRow(_list.SelectedIndex);
                };
            }
            _scope.ItemsSource = new[] { App.Text("Office.OnlyChanges"), App.Text("Office.Context"), App.Text("App.ShowAll") };
            _scope.SelectedIndex = 1;
            bar.Children.Add(_scope);
            _kinds = excel ? ["All", "Content", "Formula", "Format", "Comment", "Object"] :
                ["All", "Content", "Picture", "Format", "Comment", "Revision", "Object"];
            _filter.ItemsSource = _kinds.Select(key => App.Text("Office.Filter" + key)).ToArray();
            _filter.SelectedIndex = 0;
            bar.Children.Add(_filter);
            _previous = AddButton("TreeGit.Binary.Previous", -1);
            _next = AddButton("TreeGit.Binary.Next", 1);
            if (excel)
                bar.Children.Add(new TextBlock { [!TextBlock.TextProperty] = App.TextBinding("Office.Legend"), Margin = new Thickness(8, 5) });
            Children.Add(bar);
            SetRow(_count, 1);
            Children.Add(_count);
            ScrollViewer.SetHorizontalScrollBarVisibility(_list, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
            SetRow(_list, 2);
            Children.Add(_list);
            _sheets.ItemsSource = new[] { App.Text("Office.AllSheets") }.Concat(rows.Select(r => r.Group).Distinct()).ToArray();
            _sheets.SelectedIndex = 0;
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
            var source = _rows.Where(r => (sheet == null || r.Group == sheet) &&
                (category == null || r.Kind == category || (_scope.SelectedIndex != 0 && r.Kind == "Content" && !r.Changed))).ToArray();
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
            _list.ItemsSource = _visible;
            _previous.IsEnabled = _next.IsEnabled = _changes.Length > 0;
            if (_changes.Length > 0)
            {
                var index = Array.IndexOf(_visible, selected);
                SelectRow(index >= 0 ? index : _changes[0]);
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
                var lines = group.Where(r => r.Changed).Select(r => r.Line).Distinct().ToArray();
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
        }

        private void UpdatePosition()
        {
            var i = Array.BinarySearch(_changes, _list.SelectedIndex);
            _count.Text = _changes.Length == 0 ? App.Text("Office.NoChanges") :
                App.Text("Office.Position", i < 0 ? "–" : (i + 1).ToString(), _changes.Length) + "    " + _statistics;
        }

        internal static string FormatLabel(string value)
        {
            if (value == null) return null;
            if (value == "—") return App.Text("Office.Style.Default");
            return System.Text.RegularExpressions.Regex.Replace(value,
                @"(?<!\S)(b|i|u|strike|sz|color|highlight|rFonts|name|jc|pStyle|rStyle|shd|alignment|fgColor|bgColor|patternFill|numFmt)(?=\(|=|\s|$)",
                match => App.Text("Office.Style." + match.Value));
        }

        private static Grid RenderRow(OfficeRow row)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
            // Avalonia clears the item before detaching its recycled presenter.
            if (row == null) return grid;
            if (row.Kind == "Gap")
            {
                var gap = new TextBlock { Text = "⋯", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center };
                SetColumnSpan(gap, 2);
                grid.Children.Add(gap);
                return grid;
            }
            var left = row.Kind == "Format" ? FormatLabel(row.Before) : row.Before;
            var right = row.Kind == "Format" ? FormatLabel(row.After) : row.After;
            Add(0, left, right, "Deleted");
            Add(1, right, left, "Added");
            return grid;

            void Add(int column, string text, string other, string style)
            {
                var panel = new StackPanel { Margin = new Thickness(8, 4) };
                var location = row.Location;
                var arrow = location.IndexOf(" → ", StringComparison.Ordinal);
                if (arrow >= 0)
                {
                    var suffix = location.IndexOf("  ", arrow + 3, StringComparison.Ordinal);
                    location = column == 0 ? location[..arrow] + (suffix < 0 ? "" : location[suffix..]) : location[(arrow + 3)..];
                }
                if (row.Group.Length > 0) location = row.Group + "  ·  " + location;
                if (row.Kind is "Format" or "Picture" or "Comment" or "Revision" or "Object") location += "  ·  " + App.Text("Office.Filter" + row.Kind);
                var mark = !row.Changed || text == null ? "" : column == 0 ? "−  " : "+  ";
                panel.Children.Add(new TextBlock { Text = mark + location, Opacity = 0.8, FontSize = 11, TextWrapping = TextWrapping.Wrap });
                var content = new TextBlock { TextWrapping = TextWrapping.Wrap };
                panel.Children.Add(content);
                var cell = new Border { Child = panel, Margin = new Thickness(1) };
                if (text == null) content.Text = "—";
                else if (row.Kind == "Picture")
                {
                    var bytes = column == 0 ? row.OldImage : row.NewImage;
                    if (row.Changed) cell.Bind(Border.BackgroundProperty, new DynamicResourceExtension($"Brush.Diff.{style}BG"));
                    content.Text = (bytes == null ? App.Text("Office.NoThumbnail") + " · " : "") + "SHA-256  " + text[..12];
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
                SetColumn(cell, column);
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
