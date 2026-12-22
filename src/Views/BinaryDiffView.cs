using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace SourceGit.Views
{
    public sealed class BinaryDiffView : UserControl
    {
        private readonly TextBlock _summary = new() { Margin = new Thickness(8, 4), TextWrapping = TextWrapping.Wrap };
        private readonly TextBlock _oldTitle = new() { Margin = new Thickness(8, 4), TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly TextBlock _newTitle = new() { Margin = new Thickness(8, 4), TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly TextBox _address = new() { Width = 116, [!TextBox.WatermarkProperty] = App.TextBinding("TreeGit.Binary.AddressHint"), Margin = new Thickness(4, 0) };
        private readonly ScrollBar _scroll = new() { Orientation = Avalonia.Layout.Orientation.Vertical, SmallChange = 1 };
        private readonly DockPanel _officeInfo = new() { IsVisible = false };
        private readonly TextBlock _officeTitle = new() { Name = "OfficeTitle", FontWeight = FontWeight.SemiBold,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, Margin = new Thickness(8, 4), TextWrapping = TextWrapping.Wrap };
        private readonly Button _mode = new() { IsVisible = false, Margin = new Thickness(4, 2) };
        private Models.OfficePreviewException _officeFailure;
        private readonly TextBlock _officeStatus = new() { IsVisible = false, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 4) };
        private readonly ContentControl _office = new() { IsVisible = false, HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Stretch };
        private readonly WrapPanel _toolbar;
        private readonly Grid _hex;
        private readonly StackPanel _actions = new();
        private readonly CompareSplitGrid _titles = new() { ColumnDefinitions = new ColumnDefinitions("*,8,*") };
        private readonly Grid _root = new() { RowDefinitions = new RowDefinitions("Auto,Auto,*") };
        private readonly Button _retry = new() { Name = "RetryBinaryDiff", IsVisible = false, Margin = new Thickness(2), Padding = new Thickness(8, 3) };
        private readonly HexPane _left;
        private readonly HexPane _right;
        private CancellationTokenSource _cancel;
        private ComparisonSession _session;
        private ComparisonSession _sharedSession;
        private Models.BinaryComparison _comparison;
        private byte[] _visibleOldBytes;
        private byte[] _visibleNewBytes;
        private long _visibleOffset;
        private int _visibleCount;
#if INTEGRATION_TESTS
        private int _visiblePairReads;
#endif
        private Task _navigation = Task.CompletedTask;
        private int _navigationVersion;
        private long _selected = -1;
        private int _bytesPerRow = 16;
        private bool _attached;
        private readonly bool _allowSeparateWindow;
        private readonly Button _separateWindowButton;
        private string _errorDetails;
        public string Status { get; private set; } = "loading";
        public long SelectedOffset => _selected;
        public long DifferentBytes => _comparison?.DifferentBytes ?? 0;
        public long OldSize => _comparison?.OldSize ?? 0;
        public long NewSize => _comparison?.NewSize ?? 0;
        public long TopOffset => (long)_scroll.Value * _bytesPerRow;
        public int BytesPerRow => _bytesPerRow;
        public object Inspect() => new { status = Status, file = (DataContext as Models.BinaryDiff)?.FilePath,
#if INTEGRATION_TESTS
            snapshotDirectory = _comparison?.SnapshotDirectory,
            visiblePairReads = _visiblePairReads,
#endif
            oldRevision = (DataContext as Models.BinaryDiff)?.OldRevision, newRevision = (DataContext as Models.BinaryDiff)?.NewRevision,
            oldTitle = _oldTitle.Text, newTitle = _newTitle.Text,
            summary = _summary.Text, errorDetails = _errorDetails, oldSize = OldSize, newSize = NewSize,
            differentBytes = DifferentBytes, selectedOffset = SelectedOffset, topOffset = TopOffset, bytesPerRow = BytesPerRow,
            leftPaneWidth = _left.Bounds.Width, rightPaneWidth = _right.Bounds.Width,
            requiredPaneWidth = LayoutFor(_bytesPerRow).RequiredWidth,
            oldHex = _comparison == null ? null : Convert.ToHexString(_comparison.Read(true, TopOffset, 256)),
            newHex = _comparison == null ? null : Convert.ToHexString(_comparison.Read(false, TopOffset, 256)) };

        public BinaryDiffView() : this(true) { }

        private BinaryDiffView(bool allowSeparateWindow)
        {
            _allowSeparateWindow = allowSeparateWindow;
            _left = new HexPane(this, true);
            _right = new HexPane(this, false);
            var root = _root;
            root.Bind(BackgroundProperty, new DynamicResourceExtension("Brush.Contents"));
            var header = new DockPanel();
            DockPanel.SetDock(_mode, Dock.Right);
            header.Children.Add(_mode);
            _officeStatus.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("Brush.OperationWarning"));
            _officeInfo.Children.Add(_officeTitle);
            header.Children.Add(new StackPanel { Children = { _officeInfo, _officeStatus, _summary } });
            _actions.Children.Add(header);
            root.Children.Add(_actions);
            _mode.Click += (_, _) => SetOfficeMode(!_office.IsVisible);
            var toolbar = _toolbar = new WrapPanel { Margin = new Thickness(6, 2), Orientation = Avalonia.Layout.Orientation.Horizontal };
            AddButton(toolbar, "TreeGit.Binary.First", async () => await NavigateAsync("first"));
            AddButton(toolbar, "TreeGit.Binary.Previous", async () => await NavigateAsync("previous"));
            AddButton(toolbar, "TreeGit.Binary.Next", async () => await NavigateAsync("next"));
            AddButton(toolbar, "TreeGit.Binary.Last", async () => await NavigateAsync("last"));
            var jump = new StackPanel { Name = "BinaryJumpGroup", Orientation = Avalonia.Layout.Orientation.Horizontal };
            jump.Children.Add(_address);
            AddButton(jump, "TreeGit.Binary.GoTo", Jump);
            toolbar.Children.Add(jump);
            if (allowSeparateWindow) _separateWindowButton = AddButton(toolbar, "TreeGit.Binary.SeparateWindow", OpenComparisonWindow);
            App.BindText(_retry, ContentControl.ContentProperty, "BinaryDiff.Retry");
            _retry.Classes.Add("flat"); _retry.Click += (_, _) => Retry();
            toolbar.Children.Add(_retry);
            _actions.Children.Add(toolbar);
            _titles.Children.Add(_oldTitle);
            Grid.SetColumn(_newTitle, 2);
            _titles.Children.Add(_newTitle);
            Grid.SetRow(_titles, 1);
            root.Children.Add(_titles);
            var content = _hex = new CompareSplitGrid { ColumnDefinitions = new ColumnDefinitions("*,8,*"), Divider = true };
            var left = new DockPanel();
            var right = new DockPanel();
            var mirror = CompareSplitGrid.Mirror(_scroll);
            DockPanel.SetDock(mirror, Dock.Right);
            DockPanel.SetDock(_scroll, Dock.Right);
            left.Children.Add(mirror);
            left.Children.Add(_left);
            right.Children.Add(_scroll);
            right.Children.Add(_right);
            content.Children.Add(left);
            Grid.SetColumn(right, 2);
            content.Children.Add(right);
            Grid.SetRow(content, 2); root.Children.Add(content);
            Grid.SetRow(_office, 2);
            root.Children.Add(_office);
            Content = root;
            _scroll.PropertyChanged += (_, e) =>
            {
                if (e.Property != RangeBase.ValueProperty) return;
                _navigationVersion++;
                Redraw();
            };
            SizeChanged += (_, _) => ResizeRows();
            _left.SizeChanged += (_, _) => ResizeRows();
            _right.SizeChanged += (_, _) => ResizeRows();
            PointerWheelChanged += (_, e) =>
            {
                _navigationVersion++;
                if (_office.IsVisible) return;
                _scroll.Value = Math.Clamp(_scroll.Value - e.Delta.Y * 3, 0, _scroll.Maximum);
                e.Handled = true;
            };
            _address.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Jump(); e.Handled = true; } };
        }

        private static Button AddButton(Panel panel, string label, Action action)
        {
            var button = new Button { [!ContentControl.ContentProperty] = App.TextBinding(label), Margin = new Thickness(2), Padding = new Thickness(8, 3) };
            button.Classes.Add("flat"); button.Click += (_, _) => action(); panel.Children.Add(button);
            return button;
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            if (_separateWindowButton != null) _separateWindowButton.IsVisible = TopLevel.GetTopLevel(this) is not InternalDiffWindow;
            if (this.FindAncestorOfType<FileCompareView>() is { } local)
            {
                _root.Children.Remove(_actions);
                _mode.Margin = new Thickness(4, 0);
                _mode.Padding = new Thickness(8, 3);
                _mode.Classes.Set("flat", true);
                local.Actions.Children.Add(_actions);
            }
            else if (_actions.Parent == null) _root.Children.Add(_actions);
            base.OnAttachedToVisualTree(e); _attached = true; App.LocaleChanged += RefreshLocalizedLabels; Reload();
        }
        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            _attached = false; App.LocaleChanged -= RefreshLocalizedLabels; Stop();
            if (_actions.Parent is StackPanel external)
            {
                external.Children.Remove(_actions);
            }
            base.OnDetachedFromVisualTree(e);
        }
        protected override void OnDataContextChanged(EventArgs e)
        {
            base.OnDataContextChanged(e); if (_attached) Reload();
        }

        private void RefreshLocalizedLabels()
        {
            if (DataContext is not Models.BinaryDiff diff) return;
            _titles.IsVisible = _actions.Parent == _root;
            if (diff.IsFilePair)
            {
                _oldTitle.Text = App.Text("FileCompare.Left") + " · " + System.IO.Path.GetFileName(diff.OldFilePath);
                _newTitle.Text = App.Text("FileCompare.Right") + " · " + System.IO.Path.GetFileName(diff.FilePath);
            }
            else
            {
                _oldTitle.Text = App.Text("TreeGit.Binary.OldPrefix") + Label(diff.OldRevision, diff.NewRevision) + " · " + DisplayPath(diff.OldFilePath);
                _newTitle.Text = App.Text("TreeGit.Binary.NewPrefix") + Label(diff.NewRevision) + " · " + Native.OS.FormatLocalPath(diff.FilePath);
            }
            if (_officeStatus.IsVisible) ShowOfficeFailure();
            if (_mode.IsVisible) SetOfficeMode(_office.IsVisible);
            if (Status == "error")
                _summary.Text = App.Text("BinaryDiff.LoadFailed");
            else if (_comparison is { } comparison)
            {
                _summary.Text = _session.IsIndexed
                    ? _titles.IsVisible ? App.Text("TreeGit.Binary.Summary", comparison.OldSize, comparison.NewSize, comparison.DifferentBytes)
                        : App.Text("FileCompare.Difference", comparison.DifferentBytes)
                    : App.Text("TreeGit.Binary.Indexing");
            }
            else _summary.Text = App.Text("TreeGit.Binary.Loading");
            if (_comparison is { } snapshot)
            {
                _oldTitle.Text += App.Text("TreeGit.Binary.ByteCount", snapshot.OldSize);
                _newTitle.Text += App.Text("TreeGit.Binary.ByteCount", snapshot.NewSize);
            }
            _left.InvalidateVisual(); _right.InvalidateVisual();
        }

        private void ShowOfficeFailure()
        {
            _officeStatus.Text = _officeFailure == null ? App.Text("Office.Fallback") :
                App.Text("Office.Reason", App.Text(_officeFailure.Old ? "Diff.Old" : "Diff.New"),
                    App.Text("Office." + _officeFailure.Reason));
            _officeStatus.IsVisible = true;
        }

        private void SetOfficeMode(bool show)
        {
            _officeInfo.IsVisible = _office.IsVisible = show;
            if (_office.Content is OfficeDiffView office) office.Actions.IsVisible = show;
            _summary.IsVisible = _toolbar.IsVisible = _hex.IsVisible = !show;
            _mode.Content = App.Text(show ? "Office.Hex" : "Office.Content");
        }

        private async void Stop()
        {
            if (_office.Content is OfficeDiffView office)
            {
                _actions.Children.Remove(office.Actions);
                _officeInfo.Children.Remove(office.Statistics);
            }
            _office.Content = null;
            _officeFailure = null;
            _mode.IsVisible = _officeStatus.IsVisible = false;
            SetOfficeMode(false);
            var cancellation = _cancel; _cancel = null; cancellation?.Cancel();
            var session = _session; _session = null; _comparison = null;
            _visibleOldBytes = _visibleNewBytes = null;
            var navigation = _navigation; _navigation = Task.CompletedTask;
            _selected = -1; _address.Text = string.Empty; ResizeRows();
            _navigationVersion = 0;
            await navigation;
            if (session != null) await session.ReleaseAsync();
            cancellation?.Dispose();
        }

        private async void Reload()
        {
            Stop();
            if (DataContext is not Models.BinaryDiff diff) return;
            var cancellation = new CancellationTokenSource(); _cancel = cancellation;
            var token = cancellation.Token;
            var session = _sharedSession?.Retain() ?? new ComparisonSession(diff);
            _sharedSession = null;
            _session = session;
            _retry.IsVisible = false; _errorDetails = null;
            Status = "loading"; _summary.Text = App.Text("TreeGit.Binary.Loading");
            RefreshLocalizedLabels();
            try
            {
                var comparison = await session.Snapshots.WaitAsync(token);
                if (_cancel != cancellation) return;
                _comparison = comparison; _selected = -1;
                RefreshLocalizedLabels();
                ResizeRows();
                if (!session.IsIndexed)
                    await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background, token);
                await session.IndexAsync(comparison).WaitAsync(token);
                if (_cancel != cancellation) return;
                if (_navigationVersion == 0 && TopOffset == 0) await NavigateAsync("first");
                if (_cancel != cancellation || Status == "error") return;
                Status = "ready";
                RefreshLocalizedLabels();
                var path = diff.FilePath == "/dev/null" ? diff.OldFilePath : diff.FilePath;
                if (!diff.SkipOffice && Models.OfficeComparison.Supports(path))
                {
                    try
                    {
                        var rows = await session.ReadOfficeAsync(comparison, path).WaitAsync(token);
                        if (_cancel != cancellation) return;
                        var extension = System.IO.Path.GetExtension(path).ToLowerInvariant();
                        var previousExtension = System.IO.Path.GetExtension(diff.OldFilePath)?.ToLowerInvariant();
                        if (diff.IsFilePair && previousExtension is ".xls" or ".doc") extension = previousExtension;
                        var excel = extension is ".xls" or ".xlsx";
                        _officeTitle.Text = App.Text(extension switch
                        {
                            ".xls" => "Office.LegacyExcel",
                            ".doc" => "Office.LegacyWord",
                            _ => excel ? "Office.Excel" : "Office.Word",
                        });
                        var preview = new OfficeDiffView(rows, excel, diff.IsFilePair);
                        _actions.Children.Insert(0, preview.Actions);
                        _officeInfo.Children.Add(preview.Statistics);
                        _office.Content = preview;
                        _mode.IsVisible = true;
                        SetOfficeMode(true);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        if (_cancel != cancellation) return;
                        _officeFailure = ex as Models.OfficePreviewException;
                        ShowOfficeFailure();
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { ReportFailure(cancellation, ex); }
        }

        private void ReportFailure(CancellationTokenSource cancellation, Exception error)
        {
            if (_cancel != cancellation) return;
            Status = "error"; _errorDetails = error.Message;
            _summary.Text = App.Text("BinaryDiff.LoadFailed"); _retry.IsVisible = true;
        }

        public void Retry()
        {
            if (_attached && Status == "error") Reload();
        }

        private static string Label(string revision, string comparedRevision = null)
        {
            if (revision == null) return App.Text("TreeGit.Binary.WorkingTree");
            if (revision.Length == 0) return App.Text("TreeGit.Binary.Index");
            if (comparedRevision != null && revision == comparedRevision + "^") return App.Text("Diff.Source.Parent");
            // Shorten only object IDs. Truncating refs or revision expressions
            // can hide their distinguishing suffix, including a parent '^'.
            return revision.Length > 14 && revision.All(Uri.IsHexDigit) ? revision[..12] : revision;
        }

        public async Task NavigateAsync(string action)
        {
            if (_comparison == null || _cancel == null) return;
            var comparison = _comparison;
            var session = _session;
            var cancellation = _cancel;
            var direction = action is "previous" or "last" ? -1 : 1;
            var current = action is "first" or "last" ? -1 : _selected;
            var request = ++_navigationVersion;
            var pending = NavigateCoreAsync(comparison, session, cancellation, current, direction, request);
            // Detaching must allow all readers to finish before releasing the session.
            _navigation = Task.WhenAll(_navigation, pending);
            await pending;
        }

        private async Task NavigateCoreAsync(Models.BinaryComparison comparison, ComparisonSession session,
            CancellationTokenSource cancellation, long current, int direction, int request)
        {
            var token = cancellation.Token;
            try
            {
                await session.IndexAsync(comparison).WaitAsync(token);
                var offset = await Task.Run(() => comparison.Navigate(current, direction, token), token);
                if (_cancel == cancellation && request == _navigationVersion && offset >= 0) GoTo(offset);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { ReportFailure(cancellation, ex); }
        }

        public void GoTo(long offset)
        {
            if (_comparison == null || offset < 0 || offset >= _comparison.Length) return;
            _navigationVersion++;
            _selected = offset; _address.Text = offset.ToString("X");
            _scroll.Value = Math.Min(_scroll.Maximum, offset / _bytesPerRow); Redraw();
        }
        private void Jump()
        {
            var text = _address.Text?.Trim() ?? "";
            if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) text = text[2..];
            if (long.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var offset)) GoTo(offset);
        }
        private const int HexPitch = 23;
        private readonly struct RowLayout(int addressWidth, int asciiStart, int fontSize, int columns)
        {
            public int AddressWidth { get; } = addressWidth;
            public int AsciiStart { get; } = asciiStart;
            public int FontSize { get; } = fontSize;
            public int Columns { get; } = columns;
            public int OffsetStart => FontSize == 10 ? 2 : 6;

            // JetBrains Mono advances 0.6 em per glyph. Keep the full ASCII caption visible.
            public int RequiredWidth => AsciiStart + Math.Max(Columns * 8, FontSize * 3);
        }

        private RowLayout LayoutFor(int columns)
        {
            var wide = _comparison?.Length > uint.MaxValue;
            var addressWidth = wide ? 102 : 74;
            var normal = new RowLayout(addressWidth, addressWidth + columns * HexPitch + 10, 12, columns);
            if (columns > 1 || Math.Min(_left.Bounds.Width, _right.Bounds.Width) >= normal.RequiredWidth)
                return normal;

            // A 144 DIP column can have just 130 DIP left beside the scrollbar.
            // Reserve 20 DIP for the highlighted byte and keep all offset digits.
            return wide ? new(80, 100, 10, 1) : new(74, 94, 12, 1);
        }

        private void ResizeRows()
        {
            var top = TopOffset;
            var paneWidth = Math.Min(_left.Bounds.Width, _right.Bounds.Width);
            _bytesPerRow = 1;
            for (var count = 16; count > 1; count /= 2)
                if (LayoutFor(count).RequiredWidth <= paneWidth)
                {
                    _bytesPerRow = count;
                    break;
                }
            var rows = Math.Max(1, Math.Floor((_left.Bounds.Height - 24) / 20));
            var total = Math.Ceiling((_comparison?.Length ?? 0) / (double)_bytesPerRow);
            _scroll.Maximum = Math.Max(0, total - rows); _scroll.ViewportSize = rows; _scroll.LargeChange = rows;
            _scroll.Value = Math.Clamp(top / _bytesPerRow, 0, _scroll.Maximum); Redraw();
        }
        private void Redraw() { _left.InvalidateVisual(); _right.InvalidateVisual(); }

        private (byte[] Old, byte[] New) ReadVisibleBytes(Models.BinaryComparison comparison, long offset, int count)
        {
            // Both panes draw the same immutable snapshots. Reuse just the
            // visible window when selecting a byte or repainting a theme.
            if (_visibleOldBytes == null || offset != _visibleOffset || count != _visibleCount)
            {
                var oldBytes = comparison.Read(true, offset, count);
                var newBytes = comparison.Read(false, offset, count);
#if INTEGRATION_TESTS
                _visiblePairReads++;
#endif
                _visibleOldBytes = oldBytes;
                _visibleNewBytes = newBytes;
                _visibleOffset = offset;
                _visibleCount = count;
            }
            return (_visibleOldBytes, _visibleNewBytes);
        }

        public void OpenComparisonWindow()
        {
            if (!_allowSeparateWindow || DataContext is not Models.BinaryDiff diff || TopLevel.GetTopLevel(this) is not Window owner || owner is InternalDiffWindow) return;
            var window = new OwnedNativeWindow { [!Window.TitleProperty] = App.TextBinding("TreeGit.Binary.WindowTitle"), Width = 1340, Height = 760, MinWidth = 640, MinHeight = 360,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Content = new BinaryDiffView(false) { DataContext = diff, _sharedSession = Status == "error" ? null : _session } };
            // Use native frame for this independent inspector, including move/resize/close.
            window.SystemDecorations = SystemDecorations.Full;
            window.KeyDown += (_, e) => { if (e.Key == Key.Escape) { window.Close(); e.Handled = true; } };
            var screen = owner.Screens.ScreenFromWindow(owner);
            if (screen != null)
            {
                // Width/Height describe the client area. Reserve room for the
                // native frame and caption, including on a small or scaled desktop.
                var area = screen.WorkingArea;
                var scaling = owner.RenderScaling;
                var maxWidth = Math.Max(1, area.Width / scaling - 32);
                var maxHeight = Math.Max(1, area.Height / scaling - 64);
                window.MinWidth = Math.Min(window.MinWidth, maxWidth);
                window.MinHeight = Math.Min(window.MinHeight, maxHeight);
                window.Width = Math.Min(window.Width, maxWidth);
                window.Height = Math.Min(window.Height, maxHeight);
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.Position = new PixelPoint(
                    area.X + (int)Math.Max(8 * scaling, (area.Width - (window.Width + 16) * scaling) / 2),
                    area.Y + (int)Math.Max(8 * scaling, (area.Height - (window.Height + 48) * scaling) / 2));
            }
            window.Show(owner);
        }

        // Both inspectors keep the same immutable pair and one difference index.
        // The final view releases the files after snapshot work and readers finish.
        private sealed class ComparisonSession
        {
            private readonly CancellationTokenSource _lifetime = new();
            private Task _index;
            private readonly string _previousPath;
            private Task<System.Collections.Generic.List<Models.OfficeRow>> _document;

            public Task<System.Collections.Generic.List<Models.OfficeRow>> ReadOfficeAsync(Models.BinaryComparison comparison, string path)
                => _document ??= Task.Run(() => Models.OfficeComparison.Compare(comparison, path, _lifetime.Token, _previousPath), _lifetime.Token);

            private int _views = 1;
            public Task<Models.BinaryComparison> Snapshots { get; }

            public ComparisonSession(Models.BinaryDiff diff)
            {
                _previousPath = diff.IsFilePair ? diff.OldFilePath : null;
                Snapshots = Commands.BinarySnapshots.LoadAsync(diff, _lifetime.Token);
            }
            public bool IsIndexed => _index?.IsCompletedSuccessfully == true;

            public ComparisonSession Retain()
            {
                _views++;
                return this;
            }

            public Task IndexAsync(Models.BinaryComparison comparison) => _index ??= comparison.ScanAsync(_lifetime.Token);

            public async Task ReleaseAsync()
            {
                if (--_views != 0) return;
                _lifetime.Cancel();
                try
                {
                    using var comparison = await Snapshots;
                    if (_index != null) await _index;
                    if (_document != null) await _document;
                }
                catch (Exception)
                {
                    // Load and scan failures are reported by the view that requested them.
                }
                finally { _lifetime.Dispose(); }
            }
        }

        private static string DisplayPath(string path) =>
            path == "/dev/null" ? App.Text("Diff.Source.Empty") : Native.OS.FormatLocalPath(path);

        private sealed class HexPane(BinaryDiffView owner, bool old) : Control
        {
            static HexPane() => AffectsRender<HexPane>(ThemeVariantScope.ActualThemeVariantProperty);

            public override void Render(DrawingContext context)
            {
                base.Render(context);
                if (owner._comparison is not { } comparison) return;
                using var clip = context.PushClip(new Rect(Bounds.Size));
                var fg = this.FindResource("Brush.FG1") as IBrush ?? Brushes.Black;
                var dim = this.FindResource("Brush.FG2") as IBrush ?? Brushes.Gray;
                var changed = new SolidColorBrush(old ? Color.FromArgb(75, 240, 90, 90) : Color.FromArgb(75, 50, 190, 100));
                var highlight = this.FindResource(old ? "Brush.Diff.DeletedHighlight" : "Brush.Diff.AddedHighlight") as IBrush
                    ?? (old ? Brushes.IndianRed : Brushes.SeaGreen);
                var addressHighlight = this.FindResource("Brush.Diff.EmptyBG") as IBrush;
                var typeface = new Typeface("fonts:SourceGit#JetBrains Mono NL");
                var boldTypeface = new Typeface(typeface.FontFamily, FontStyle.Normal, FontWeight.Bold);
                var layout = owner.LayoutFor(owner._bytesPerRow);
                var fontSize = layout.FontSize;
                const double highlightGap = 1.5;
                var space = new FormattedText(" ", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, fontSize, fg);
                var halfSpace = space.WidthIncludingTrailingWhitespace / 2;
                void Text(string value, double x, double y, IBrush brush, bool bold = false, IBrush background = null, bool padHex = false)
                {
                    var text = new FormattedText(value, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                        bold ? boldTypeface : typeface, fontSize, brush);
                    if (background != null)
                    {
                        var advance = text.WidthIncludingTrailingWhitespace;
                        var width = padHex ? Math.Min(advance + 2 * halfSpace, HexPitch - highlightGap) : advance;
                        context.FillRectangle(background, new Rect(x + (advance - width) / 2, y - 1, width, 19));
                    }
                    context.DrawText(text, new Point(x, y));
                }
                var columns = layout.Columns; var offset = owner.TopOffset;
                var rows = Math.Max(0, (int)Math.Ceiling((Bounds.Height - 24) / 20));
                var count = rows * columns;
                var (oldBytes, newBytes) = owner.ReadVisibleBytes(comparison, offset, count);
                var (a, b) = old ? (oldBytes, newBytes) : (newBytes, oldBytes);
                Text(App.Text("TreeGit.Binary.Offset"), layout.OffsetStart, 3, dim);
                var addressWidth = layout.AddressWidth;
                for (var c = 0; c < columns; c++) Text(c.ToString("X2"), addressWidth + c * HexPitch, 3, dim);
                Text("ASCII", layout.AsciiStart, 3, dim);
                for (var row = 0; row < rows; row++)
                {
                    var rowOffset = offset + row * columns;
                    if (rowOffset >= comparison.Length) break;
                    var y = 26 + row * 20;
                    Text(rowOffset.ToString(comparison.Length > uint.MaxValue ? "X12" : "X8"), layout.OffsetStart, y, dim);
                    for (var c = 0; c < columns; c++)
                    {
                        var i = row * columns + c;
                        if (offset + i >= comparison.Length) break;
                        var x = addressWidth + c * HexPitch;
                        var asciiX = layout.AsciiStart + c * 8;
                        var different = Models.BinaryComparison.Different(a, b, i);
                        var selected = offset + i == owner._selected;
                        IBrush background = different ? changed : null;
                        if (selected)
                            background = different ? highlight : addressHighlight;
                        Text(i < a.Length ? a[i].ToString("X2") : "--", x, y, fg, selected, background, padHex: selected && different);
                        Text(i < a.Length ? a[i] is >= 32 and <= 126 ? ((char)a[i]).ToString() : "." : "·", asciiX, y, fg, selected, background);
                    }
                }
            }
        }
    }
}
