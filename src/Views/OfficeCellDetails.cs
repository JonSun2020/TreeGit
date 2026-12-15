using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using SourceGit.Models;

namespace SourceGit.Views
{
    internal sealed class OfficeCellDetails : CompareSplitGrid
    {
        private readonly TextBlock[] _addresses = [new(), new()];
        private readonly SelectableTextBlock[] _values = [new(), new()];
        private readonly ScrollViewer[] _scroll = [new(), new()];

        public OfficeCellDetails(bool single = false)
        {
            ColumnDefinitions = new ColumnDefinitions(single ? "*" : "*,8,*");
            for (var i = 0; i < (single ? 1 : 2); i++)
            {
                var panel = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(6, 4) };
                var address = _addresses[i];
                address.MaxWidth = 128;
                address.TextTrimming = TextTrimming.CharacterEllipsis;
                address.Margin = new Thickness(0, 0, 10, 0);
                address.Opacity = .78;
                panel.Children.Add(address);
                var value = _values[i];
                value.Name = i == 0 ? "OldCellDetail" : "NewCellDetail";
                value.TextWrapping = TextWrapping.Wrap;
                var scroll = _scroll[i];
                scroll.MaxHeight = 110;
                scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
                scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                scroll.Content = value;
                SetColumn(scroll, 1);
                panel.Children.Add(scroll);
                SetColumn(panel, i * 2);
                Children.Add(panel);
            }
        }

        public void ShowValues(string left, string right, string a, string b)
        {
            List<TextInlineChange> changes = [];
            if (a != b)
            {
                var (start, end) = OfficeDiffView.ChangedSpan(a, b);
                var stop = b.Length - (a.Length - end);
                if (end - start + stop - start <= 4096)
                {
                    changes = TextInlineChange.Compare(a[start..end], b[start..stop]);
                    foreach (var change in changes)
                    {
                        // Word-level diff can include equal characters at a chunk edge.
                        var oldPart = a.Substring(start + change.DeletedStart, change.DeletedCount);
                        var newPart = b.Substring(start + change.AddedStart, change.AddedCount);
                        var (prefix, oldEnd) = OfficeDiffView.ChangedSpan(oldPart, newPart);
                        change.DeletedStart += prefix;
                        change.AddedStart += prefix;
                        change.AddedCount -= prefix + oldPart.Length - oldEnd;
                        change.DeletedCount = oldEnd - prefix;
                        change.DeletedStart += start;
                        change.AddedStart += start;
                    }
                }
                if (changes.Count is 0 or > 256) changes = [new(start, end - start, start, stop - start)];
            }
            for (var side = 0; side < 2; side++)
            {
                var old = side == 0;
                var value = old ? a : b;
                _addresses[side].Text = old ? left : right;
                ToolTip.SetTip(_addresses[side], _addresses[side].Text);
                var content = _values[side];
                content.Inlines.Clear();
                _scroll[side].Offset = default;
                var offset = 0;
                foreach (var change in changes)
                {
                    var index = old ? change.DeletedStart : change.AddedStart;
                    var length = old ? change.DeletedCount : change.AddedCount;
                    if (length == 0) continue;
                    if (index > offset) content.Inlines.Add(new Run(value[offset..index]));
                    var run = new Run(value.Substring(index, length)) { FontWeight = FontWeight.Bold };
                    run.Bind(TextElement.BackgroundProperty, new DynamicResourceExtension(old ? "Brush.Diff.DeletedHighlight" : "Brush.Diff.AddedHighlight"));
                    content.Inlines.Add(run);
                    offset = index + length;
                }
                if (offset < value.Length) content.Inlines.Add(new Run(value[offset..]));
            }
        }
    }
}
