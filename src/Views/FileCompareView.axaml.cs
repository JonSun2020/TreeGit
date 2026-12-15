using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;

namespace SourceGit.Views
{
    internal sealed class FileCompareWindow : Window
    {
        public FileCompareWindow()
        {
            Title = App.Text("FileCompare.Title") + " - TreeGit";
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            var screen = Screens.Primary;
            var width = screen == null ? 1200 : Math.Max(1, screen.WorkingArea.Width / screen.Scaling - 32);
            var height = screen == null ? 780 : Math.Max(1, screen.WorkingArea.Height / screen.Scaling - 64);
            MinWidth = Math.Min(640, width);
            MinHeight = Math.Min(400, height);
            Width = Math.Min(1200, width);
            Height = Math.Min(780, height);
            Content = new FileCompareView();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (!e.Handled && e.Key == Key.Escape) Close();
        }
    }

    public partial class FileCompareView : UserControl
    {
        internal StackPanel Actions => FileActions;
        private readonly ViewModels.DiffViewSettings _settings = new();
        private string _left;
        private string _right;
        private ViewModels.DiffContext _current;

        public FileCompareView()
        {
            InitializeComponent();
            // Keep accepting files even when a child editor handles the event.
            AddHandler(DragDrop.DragOverEvent, OnFilesOver, RoutingStrategies.Bubble, handledEventsToo: true);
            AddHandler(DragDrop.DropEvent, OnFilesDrop, RoutingStrategies.Bubble, handledEventsToo: true);
            CompareMode.ItemsSource = new[] { App.Text("FileCompare.Auto"), App.Text("FileCompare.Text"), App.Text("Office.Hex") };
            CompareMode.SelectedIndex = 0;
            CompareMode.SelectionChanged += (_, _) => Compare();
            Compare();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            ResetPreview();
            base.OnDetachedFromVisualTree(e);
        }

        private async void OnChoose(object sender, RoutedEventArgs e)
        {
            var host = TopLevel.GetTopLevel(this);
            if (host == null) return;
            var left = sender == ChooseLeft || sender == LeftDrop;
            try
            {
                var files = await host.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = App.Text(left ? "FileCompare.Left" : "FileCompare.Right"),
                    AllowMultiple = true,
                    FileTypeFilter = [FilePickerFileTypes.All],
                });
                if (files.Count > 0 && TopLevel.GetTopLevel(this) == host)
                    Accept(files.Take(3).Select(f => f.TryGetLocalPath()).ToArray(), left);
            }
            catch (Exception) { Message("FileCompare.Unreadable"); }
        }

        private bool IsLeftTarget(DragEventArgs e)
        {
            if (e.Source is Visual source)
            {
                if (source == LeftPane || LeftPane.IsVisualAncestorOf(source)) return true;
                if (source == RightPane || RightPane.IsVisualAncestorOf(source)) return false;
            }
            return e.GetPosition(DropArea).X < DropArea.ColumnDefinitions[0].ActualWidth + 4;
        }

        private void OnFilesOver(object sender, DragEventArgs e)
        {
            var file = e.DataTransfer.Contains(DataFormat.File);
            var left = IsLeftTarget(e);
            Grid.SetColumn(DropHighlight, left ? 0 : 2);
            DropHighlight.IsVisible = file;
            ChooseLeft.Classes.Set("drag", file && left);
            ChooseRight.Classes.Set("drag", file && !left);
            e.DragEffects = file ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void OnFilesLeave(object sender, DragEventArgs e)
        {
            DropHighlight.IsVisible = false;
            ChooseLeft.Classes.Remove("drag");
            ChooseRight.Classes.Remove("drag");
        }

        private void OnFilesDrop(object sender, DragEventArgs e)
        {
            OnFilesLeave(sender, e);
            e.Handled = true;
            e.DragEffects = DragDropEffects.None;
            try
            {
                var files = (e.DataTransfer.TryGetFiles() ?? []).Take(3).Select(f => f.TryGetLocalPath()).ToArray();
                if (Accept(files, IsLeftTarget(e)))
                    e.DragEffects = DragDropEffects.Copy;
            }
            catch (Exception) { Message("FileCompare.Unreadable"); }
        }

        private bool Accept(string[] paths, bool left)
        {
            if (paths.Length is < 1 or > 2 || paths.Any(p => !Path.IsPathFullyQualified(p ?? "") || !File.Exists(p)))
            {
                Message("FileCompare.Invalid");
                return false;
            }
            if (paths.Length == 2) (_left, _right) = (paths[0], paths[1]);
            else if (left) _left = paths[0];
            else _right = paths[0];
            Compare();
            return true;
        }

        private void OnClear(object sender, RoutedEventArgs e)
        {
            _left = _right = null;
            Compare();
        }

        private void OnSwap(object sender, RoutedEventArgs e)
        {
            (_left, _right) = (_right, _left);
            Compare();
        }

        private void OnRefresh(object sender, RoutedEventArgs e) => Compare();

        private void ResetPreview()
        {
            ClearPanes();
            Comparison.Content = null;
            FileActions.Children.Clear();
            Comparison.IsVisible = false;
            if (_current == null) return;
            _current.PropertyChanged -= OnComparisonChanged;
            _current.CloseFilePair();
            _current = null;
        }

        private void Compare()
        {
            ResetPreview();
            Message(null);
            Label(ChooseLeft, LeftName, LeftFolder, LeftBytes, _left, "FileCompare.Left");
            Label(ChooseRight, RightName, RightFolder, RightBytes, _right, "FileCompare.Right");
            ClearPair.IsEnabled = SwapFiles.IsEnabled = RefreshPair.IsEnabled = _left != null || _right != null;
            Panes.IsVisible = true;
            LeftDrop.IsVisible = _left == null;
            RightDrop.IsVisible = _right == null;
            LeftPreview.IsVisible = _left != null;
            RightPreview.IsVisible = _right != null;
            if (_left != null) LeftPreview.Content = Reading(App.Text("FileCompare.Loading"));
            if (_right != null) RightPreview.Content = Reading(App.Text("FileCompare.Loading"));
            var mode = (ViewModels.FileCompareMode)CompareMode.SelectedIndex;
            if (_left == null || _right == null)
            {
                if (_left != null) _ = PreviewAsync(LeftPreview, _left, mode);
                if (_right != null) _ = PreviewAsync(RightPreview, _right, mode);
                return;
            }
            _current = new ViewModels.DiffContext(_left, _right, mode, _settings);
            _current.PropertyChanged += OnComparisonChanged;
            Comparison.Content = new DiffView { DataContext = _current, IsVisible = false };

            static void Label(Button button, TextBlock title, TextBlock folder, TextBlock bytes, string path, string key)
            {
                title.Text = App.Text(key) + (path == null ? "" : "  ·  " + Path.GetFileName(path));
                folder.Text = path == null ? App.Text("FileCompare.Choose") : Path.GetDirectoryName(path);
                bytes.Text = "";
                try
                {
                    if (path != null) bytes.Text = App.Text("FileCompare.Bytes", new FileInfo(path).Length);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                ToolTip.SetTip(button, path ?? App.Text(key));
            }
        }

        private void OnComparisonChanged(object sender, PropertyChangedEventArgs e)
        {
            if (sender != _current || e.PropertyName is not (nameof(ViewModels.DiffContext.Content) or nameof(ViewModels.DiffContext.FileNotice)))
                return;
            if (Comparison.Content is not DiffView view) return;
            var equal = _current.Content as Models.NoOrEOLChange;
            view.ShowFileTools(_current.Content is ViewModels.TextDiffContext || _current.CanChooseEncoding && equal == null);
            Comparison.IsVisible = view.IsVisible = _current.Content != null && equal == null;
            Panes.IsVisible = !view.IsVisible;
            if (equal != null)
            {
                if (e.PropertyName == nameof(ViewModels.DiffContext.Content))
                {
                    LeftPreview.Content = Editor(equal.LeftText ?? "");
                    RightPreview.Content = Editor(equal.RightText ?? "");
                    LinkPreviewScroll((Control)LeftPreview.Content, (Control)RightPreview.Content);
                }
                Message("Diff.NoChange");
                return;
            }
            if (_current.Content == null && _current.FileNotice != null)
            {
                LeftPreview.Content = Reading(Path.GetFileName(_left));
                RightPreview.Content = Reading(Path.GetFileName(_right));
            }
            Message(_current.FileNotice);
        }

        private static void LinkPreviewScroll(Control left, Control right)
        {
            // Matching files use two independent read-only editors, outside TextDiffView.
            left.AddHandler(ScrollViewer.ScrollChangedEvent, (_, e) => Follow(e, right), RoutingStrategies.Bubble, true);
            right.AddHandler(ScrollViewer.ScrollChangedEvent, (_, e) => Follow(e, left), RoutingStrategies.Bubble, true);

            static void Follow(ScrollChangedEventArgs e, Control peer)
            {
                if (e.Source is not ScrollViewer source || peer.FindDescendantOfType<ScrollViewer>() is not { } target) return;
                var offset = target.Offset;
                if (e.OffsetDelta.Y != 0) offset = offset.WithY(source.Offset.Y);
                if (e.OffsetDelta.X != 0 && e.ViewportDelta.X == 0)
                    offset = offset.WithX(Math.Min(source.Offset.X, Math.Max(0, target.Extent.Width - target.Viewport.Width)));
                if (target.Offset != offset) target.Offset = offset;
            }
        }

        private void Message(string key)
        {
            Notice.Text = key == null ? "" : App.Text(key);
            Notice.IsVisible = key != null;
        }
    }
}
