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
        private readonly ComboBox _sheets = new() { MaxWidth = 200, Margin = new Thickness(4) };
        private readonly CheckBox _onlyChanges = new() { IsChecked = true, Margin = new Thickness(8, 0) };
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
            App.BindText(_onlyChanges, ContentControl.ContentProperty, "Office.OnlyChanges");
            bar.Children.Add(_onlyChanges);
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
            _onlyChanges.IsCheckedChanged += (_, _) => RefreshRows();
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
            _visible = _rows.Where(r => (sheet == null || r.Group == sheet) &&
                (_onlyChanges.IsChecked != true || r.Changed)).ToArray();
            _changes = Enumerable.Range(0, _visible.Length).Where(i => _visible[i].Changed).ToArray();
            _list.ItemsSource = _visible;
            _previous.IsEnabled = _next.IsEnabled = _changes.Length > 0;
            if (_changes.Length > 0) SelectRow(_changes[0]);
            UpdatePosition();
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
            _list.ScrollIntoView(index);
        }

        private void UpdatePosition()
        {
            var i = Array.BinarySearch(_changes, _list.SelectedIndex);
            _count.Text = _changes.Length == 0 ? App.Text("Office.NoChanges") :
                App.Text("Office.Position", i < 0 ? "–" : (i + 1).ToString(), _changes.Length);
        }

        private static Grid RenderRow(OfficeRow row)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
            // Avalonia clears the item before detaching its recycled presenter.
            if (row == null) return grid;
            Add(0, row.Before, row.After, "Deleted");
            Add(1, row.After, row.Before, "Added");
            return grid;

            void Add(int column, string text, string other, string style)
            {
                var panel = new StackPanel { Margin = new Thickness(8, 4) };
                var location = row.Group.Length == 0 ? row.Location : row.Group + "  ·  " + row.Location;
                var mark = !row.Changed || text == null ? "" : column == 0 ? "−  " : "+  ";
                panel.Children.Add(new TextBlock { Text = mark + location, Opacity = 0.8, FontSize = 11, TextWrapping = TextWrapping.Wrap });
                var content = new TextBlock { TextWrapping = TextWrapping.Wrap };
                panel.Children.Add(content);
                var cell = new Border { Child = panel, Margin = new Thickness(1) };
                if (text == null) content.Text = "—";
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
