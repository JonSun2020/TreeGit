using System;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;

namespace SourceGit.Views
{
    internal sealed class OfficeScrollPair : CompareSplitGrid
    {
        private readonly ScrollBar[] _bars;
        private bool _sync;
        public event Action Scrolled;
        public double Offset { get; private set; }
        public double Value(int side) => _bars[side].Value;

        public OfficeScrollPair(bool single = false)
        {
            ColumnDefinitions = new ColumnDefinitions(single ? "*" : "*,8,*");
            _bars = single ? [new()] : [new(), new()];
            for (var i = 0; i < _bars.Length; i++)
            {
                var bar = _bars[i];
                bar.Orientation = Orientation.Horizontal;
                bar.Name = i == 0 ? "OfficeLeftScroll" : "OfficeRightScroll";
                bar.SmallChange = 32;
                SetColumn(bar, 2 * i);
                Children.Add(bar);
                bar.PropertyChanged += (_, e) =>
                {
                    if (!_sync && e.Property == RangeBase.ValueProperty) ScrollTo(bar.Value);
                };
            }
        }

        public void Resize(double left, double right, double first, double second)
        {
            _sync = true;
            var visible = false;
            for (var i = 0; i < _bars.Length; i++)
            {
                var bar = _bars[i];
                var viewport = Math.Max(1, i == 0 ? first : second);
                bar.Maximum = Math.Max(0, (i == 0 ? left : right) - viewport);
                bar.ViewportSize = bar.LargeChange = viewport;
                bar.IsEnabled = bar.Maximum > 0;
                visible |= bar.IsEnabled;
            }
            IsVisible = visible;
            ScrollTo(Offset);
        }

        public void ScrollTo(double offset)
        {
            _sync = true;
            Offset = 0;
            foreach (var bar in _bars)
            {
                bar.Value = Math.Clamp(offset, 0, bar.Maximum);
                Offset = Math.Max(Offset, bar.Value);
            }
            _sync = false;
            Scrolled?.Invoke();
        }
    }
}
