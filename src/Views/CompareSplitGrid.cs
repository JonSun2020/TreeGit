using System;
using System.Runtime.CompilerServices;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace SourceGit.Views
{
    // A single divider position per comparison, shared by its headers, data and tracks.
    public class CompareSplitGrid : Grid
    {
        private sealed class Position
        {
            public double Ratio = .5;
            public event Action Changed;
            public void Set(double value)
            {
                if (!double.IsFinite(value) || Math.Abs(Ratio - value) < .00001) return;
                Ratio = value;
                Changed?.Invoke();
            }
        }

        private static readonly ConditionalWeakTable<Control, Position> Positions = new();
        private Position _position;
        private bool _applying;
        private bool _pending;
        private GridSplitter _handle;
        public bool Divider { get; set; }
        public event Action PaneResized;
        private double _leftWidth;
        protected override Size ArrangeOverride(Size finalSize)
        {
            var size = base.ArrangeOverride(finalSize);
            if (ColumnDefinitions.Count >= 3 && _leftWidth != ColumnDefinitions[0].ActualWidth)
            {
                _leftWidth = ColumnDefinitions[0].ActualWidth;
                PaneResized?.Invoke();
            }
            return size;
        }
        public double Ratio => _position?.Ratio ?? .5;

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            if (ColumnDefinitions.Count < 3) return;
            Control scope = this.FindAncestorOfType<FileCompareView>() ??
                (Control)this.FindAncestorOfType<BinaryDiffView>() ?? this;
            _position = Positions.GetOrCreateValue(scope);
            _position.Changed += Apply;
            if (Divider && _handle == null)
            {
                _handle = new GridSplitter
                {
                    Name = "CompareDivider", ResizeDirection = GridResizeDirection.Columns,
                    ResizeBehavior = GridResizeBehavior.PreviousAndNext,
                    HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
                    MinWidth = 1, ZIndex = 2,
                };
                _handle.Bind(BackgroundProperty, new DynamicResourceExtension("Brush.Border1"));
                _handle.DoubleTapped += (_, _) => _position?.Set(.5);
                SetColumn(_handle, 1);
                Children.Add(_handle);
            }
            Apply();
            ColumnDefinitions[0].PropertyChanged += OnWidthChanged;
            ColumnDefinitions[2].PropertyChanged += OnWidthChanged;
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            if (_position != null)
            {
                _position.Changed -= Apply;
                _position = null;
                ColumnDefinitions[0].PropertyChanged -= OnWidthChanged;
                ColumnDefinitions[2].PropertyChanged -= OnWidthChanged;
            }
            base.OnDetachedFromVisualTree(e);
        }

        private void Apply()
        {
            _applying = true;
            var left = ColumnDefinitions[0];
            var right = ColumnDefinitions[2];
            if (Divider) left.MinWidth = right.MinWidth = 144;
            if (!left.Width.IsStar || !right.Width.IsStar ||
                Math.Abs(left.Width.Value / (left.Width.Value + right.Width.Value) - Ratio) > .00001)
            {
                left.Width = new GridLength(Ratio, GridUnitType.Star);
                right.Width = new GridLength(1 - Ratio, GridUnitType.Star);
            }
            _applying = false;
        }

        private void OnWidthChanged(object sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (!Divider || _applying || _pending || e.Property != ColumnDefinition.WidthProperty) return;
            _pending = true;
            // GridSplitter writes the two star lengths in succession.
            Dispatcher.UIThread.Post(() =>
            {
                _pending = false;
                var a = ColumnDefinitions[0].Width.Value;
                var b = ColumnDefinitions[2].Width.Value;
                _position?.Set(a / (a + b));
            }, DispatcherPriority.Render);
        }

        internal static CompareSplitGrid ForList(ListBox list)
        {
            var tracks = new CompareSplitGrid { ColumnDefinitions = new ColumnDefinitions("*,8,*"), Divider = true };
            ScrollBar mirror = null;
            list.Loaded += (_, _) =>
            {
                var source = list.FindDescendantOfType<ScrollViewer>()?.GetVisualDescendants().OfType<ScrollBar>()
                    .FirstOrDefault(b => b.Orientation == Orientation.Vertical && b.Name == "PART_VerticalScrollBar");
                if (source == null || mirror != null) return;
                mirror = Mirror(source);
                tracks.Children.Add(mirror);
            };
            list.Unloaded += (_, _) =>
            {
                if (mirror != null) tracks.Children.Remove(mirror);
                mirror = null;
            };
            return tracks;
        }

        internal static ScrollBar Mirror(ScrollBar source)
        {
            var bar = new ScrollBar { Name = "LeftVertical", Orientation = Orientation.Vertical, Width = 14,
                HorizontalAlignment = HorizontalAlignment.Right };
            bar[!RangeBase.MaximumProperty] = source[!RangeBase.MaximumProperty];
            bar[!ScrollBar.ViewportSizeProperty] = source[!ScrollBar.ViewportSizeProperty];
            bar[!RangeBase.LargeChangeProperty] = source[!RangeBase.LargeChangeProperty];
            bar[!RangeBase.SmallChangeProperty] = source[!RangeBase.SmallChangeProperty];
            bar[!IsVisibleProperty] = source[!IsVisibleProperty];
            bar.Bind(RangeBase.ValueProperty, new Avalonia.Data.Binding(nameof(source.Value), Avalonia.Data.BindingMode.TwoWay) { Source = source });
            return bar;
        }
    }
}
