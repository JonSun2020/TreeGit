using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SourceGit.Views;
using VM = SourceGit.ViewModels;

// python -B tests/office_diff.py --files after a debug build. No Git repo required.
internal static class FileCompareProbe
{
    [STAThread]
    public static void Main(string[] args)
    {
        var root = args[2];
        SourceGit.Native.OS.BasicDirectories.ConfigDir = root;
        SourceGit.Native.OS.BasicDirectories.CacheDir = root;
        typeof(VM.Preferences).GetProperty("DeferDesktopServices", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, true);
        AppBuilder.Configure<Application>().UsePlatformDetect()
            .ConfigureFonts(manager => manager.AddFontCollection(new Avalonia.Media.Fonts.EmbeddedFontCollection(
                new Uri("fonts:SourceGit"), new Uri("avares://SourceGit/Resources/Fonts"))))
            .SetupWithoutStarting();
        var app = Application.Current;
        app.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
        var baseUri = new Uri("avares://SourceGit/");
        foreach (var name in new[] { "Icons", "Fonts", "Themes" })
            app.Resources.MergedDictionaries.Add(new ResourceInclude(baseUri) { Source = new Uri(baseUri, "Resources/" + name + ".axaml") });
        foreach (var entry in XDocument.Load(args[1]).Root.Elements().Where(e => e.Name.LocalName == "String"))
            app.Resources[entry.Attributes().Single(a => a.Name.LocalName == "Key").Value] = entry.Value;
        app.Styles.Add(new Avalonia.Themes.Fluent.FluentTheme());
        app.Styles.Add(new StyleInclude(baseUri) { Source = new Uri("avares://AvaloniaEdit/Themes/Fluent/AvaloniaEdit.xaml") });
        app.Styles.Add(new StyleInclude(baseUri) { Source = new Uri(baseUri, "Resources/Styles.axaml") });

        var view = new FileCompareView();
        var window = new Window { Width = 1080, Height = 610, ShowActivated = false, ShowInTaskbar = false, Opacity = 0, Content = view };
        window.Show();
        int passed = 0;
        void Check(bool value, string label)
        {
            if (!value) throw new Exception(label);
            Console.WriteLine($"PASS {++passed} {label}");
        }
        T Find<T>(string name) where T : Control => view.FindControl<T>(name);
        T Visible<T>() where T : Control => view.GetVisualDescendants().OfType<T>().FirstOrDefault(c => c.IsEffectivelyVisible);
        VM.DiffContext Current() => (Find<ContentControl>("Comparison").Content as DiffView)?.DataContext as VM.DiffContext;
        void Wait(Func<bool> ready)
        {
            var clock = Stopwatch.StartNew();
            do
            {
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                if (ready()) return;
                Thread.Sleep(15);
            } while (clock.ElapsedMilliseconds < 10000);
            throw new Exception($"Timeout {passed} {Find<TextBlock>("Notice").Text} {Current()?.Content?.GetType().Name}");
        }
        void Click(string name) => Find<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        string FileAt(string name, bool right = false) => Path.Combine(root, right ? "B" : "A", name);
        double? dropX = null;
        bool Drop(bool right, params string[] paths)
        {
            using var data = new DataTransfer();
            foreach (var path in paths)
            {
                IStorageItem file = Directory.Exists(path)
                    ? window.StorageProvider.TryGetFolderFromPathAsync(path).GetAwaiter().GetResult()
                    : window.StorageProvider.TryGetFileFromPathAsync(path).GetAwaiter().GetResult();
                data.Add(DataTransferItem.CreateFile(file));
            }
            var point = new Point(dropX ?? (right ? 850 : 100), 280);
            var drop = new DragEventArgs(DragDrop.DropEvent, data, view, point, KeyModifiers.None);
            var target = Find<Border>(right ? "RightPane" : "LeftPane");
            var source = target.IsEffectivelyVisible ? (Control)target : (Control)Visible<TextDiffView>() ?? view;
            var over = new DragEventArgs(DragDrop.DragOverEvent, data, view, point, KeyModifiers.None);
            source.RaiseEvent(over);
            var highlight = Find<Border>("DropHighlight");
            if (!highlight.IsVisible || Grid.GetColumn(highlight) != (right ? 2 : 0)) throw new Exception("wrong drop target");
            source.RaiseEvent(drop);
            if (highlight.IsVisible) throw new Exception("drop highlight not cleared");
            return drop.Handled && drop.DragEffects == DragDropEffects.Copy;
        }
        void Pair(string name) => Drop(false, FileAt(name), FileAt(name, true));
        void Text() => Wait(() => Current()?.Content is VM.TextDiffContext && Visible<TextDiffView>() != null);
        void Binary() => Wait(() => Visible<BinaryDiffView>()?.Status == "ready");
        try
        {
            Wait(() => Find<Button>("ChooseLeft").Bounds.Width > 100);
            Check(!Find<Button>("RefreshPair").IsEnabled && !Directory.Exists(Path.Combine(root, ".git")), "independent empty state");
            var output = Environment.GetEnvironmentVariable("TREEGIT_FILES_PREVIEW");
            if (output != null)
            {
                using var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(1080, 610));
                bitmap.Render(view);
                bitmap.Save(Path.Combine(output, "choose.png"));
            }
            var a = FileAt("样例 test.c");
            var b = FileAt("样例 test.c", true);
            var original = File.ReadAllBytes(a);
            var left = Find<ContentControl>("LeftPreview");
            var right = Find<ContentControl>("RightPreview");
            Check(Find<Button>("LeftDrop").Bounds.Width > 400 && Find<Button>("RightDrop").Bounds.Width > 400,
                "separate large drop targets");
            Drop(true, b);
            Wait(() => right.Content is AvaloniaEdit.TextEditor);
            Check(Find<Button>("LeftDrop").IsEffectivelyVisible && ((AvaloniaEdit.TextEditor)right.Content).Text.Contains("return 2"),
                "right text preview without left");
            Drop(true, FileAt("b.bmp", true));
            Wait(() => right.Content is Image);
            Check(((Image)right.Content).Source != null && !left.IsVisible, "single image on right");
            Drop(true, FileAt("review.docx", true));
            Wait(() => right.Content?.GetType().Name == "OfficeWordPages");
            Check(Visible<ListBox>() != null && Current() == null, "single Word on right");
            Drop(true, FileAt("review.xlsx", true));
            Wait(() => right.Content?.GetType().Name == "OfficeSheetGrid");
            Check(Visible<Grid>() != null && Current() == null, "single Excel on right");
            var previousGrid = right.Content;
            Drop(true, FileAt("report.xlsx", true));
            Wait(() => right.Content != previousGrid && right.Content?.GetType().Name == "OfficeSheetGrid");
            var canvas = right.GetVisualDescendants().OfType<Control>().Single(c => c.GetType().Name == "CanvasPane");
            canvas.RaiseEvent(new PointerPressedEventArgs(canvas, new Avalonia.Input.Pointer(23, PointerType.Mouse, true), window,
                canvas.TranslatePoint(new Point(205, 147), window).Value, 1,
                new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, 1));
            Check(right.GetVisualDescendants().OfType<SelectableTextBlock>().Any(t => t.Inlines?.Text?.Contains("108 × 54") == true),
                "single worksheet picture over cells");
            Drop(true, FileAt("firmware.bin", true));
            Wait(() => right.Content is AvaloniaEdit.TextEditor);
            Check(((AvaloniaEdit.TextEditor)right.Content).Text.Contains("00 FF 02"), "single hex on right");
            Click("SwapFiles");
            Wait(() => left.Content is AvaloniaEdit.TextEditor);
            Check(Find<Button>("RightDrop").IsEffectivelyVisible && !right.IsVisible, "swap one occupied pane");
            Check(Drop(false, a) && Current() == null, "left drop waits for right");
            Wait(() => left.Content is AvaloniaEdit.TextEditor t && t.Text.Contains("return 1"));
            Check(Find<Button>("RightDrop").IsEffectivelyVisible, "left pane independently loaded");
            Check(Drop(true, b), "right drop");
            Text();
            var text = (VM.TextDiffContext)Current().Content;
            Check(text.Data.IsDisplayOnly && !text.Option.IsLocalChange && text.Data.AddedLines == 1 && text.Data.DeletedLines == 1 &&
                text.Data.Lines.Any(l => l.Content.Contains("中文")), "read-only mixed encoding, spaces and CJK");
            Check(!view.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible &&
                (t.Text?.Contains(" → ") == true || t.Name == "DiffFileTitle")) &&
                Find<StackPanel>("FileActions").GetVisualDescendants().OfType<Button>().Any(c => c.IsEffectivelyVisible && c.Name == "BtnGotoNextChange"),
                "text toolbar above headers and no duplicate arrow title");
            Check(!view.GetVisualDescendants().OfType<Button>().Any(c => c.IsEffectivelyVisible && c.Name == "BtnOpenExternalMergeTool"), "no external merge");
            var other = FileAt("wide.txt", true);
            Drop(true, other);
            Text();
            Check(((VM.TextDiffContext)Current().Content).Option.OrgPath == a &&
                ((VM.TextDiffContext)Current().Content).Option.Path == other, "drop over right diff keeps left");
            Drop(false, b);
            Text();
            Check(((VM.TextDiffContext)Current().Content).Option.OrgPath == b &&
                ((VM.TextDiffContext)Current().Content).Option.Path == other, "drop over left diff keeps right");
            Drop(false, a, b);
            Text();
            Click("SwapFiles");
            Text();
            Check(((VM.TextDiffContext)Current().Content).Option.Path == a, "swap");
            Check(!Drop(false, root) && Find<TextBlock>("Notice").IsVisible && Current().Content != null, "folder rejected without discarding result");
            Check(!Drop(true, a, b, b), "reject three files");
            Pair("wide.txt");
            Text();
            Check(((VM.TextDiffContext)Current().Content).Data.Lines.Any(l => l.Content.Contains("测量")), "wide characters");
            Find<ComboBox>("CompareMode").SelectedIndex = 2;
            Binary();
            Check(Visible<BinaryDiffView>().DifferentBytes > 0, "explicit hex");
            Find<ComboBox>("CompareMode").SelectedIndex = 0;
            Pair("firmware.bin");
            Binary();
            Check(Visible<BinaryDiffView>().DifferentBytes == 1, "automatic binary");
            Drop(false, FileAt("a.png"), FileAt("b.bmp", true));
            Wait(() => Visible<ImageDiffView>() != null);
            Check(Current().Content is SourceGit.Models.ImageDiff { Old: not null, New: not null }, "mixed image formats");
            foreach (var name in new[] { "review.docx", "review.xlsx", "legacy.doc", "legacy.xls" })
            {
                Pair(name);
                Wait(() => view.GetVisualDescendants().Any(v => v.IsEffectivelyVisible && v.GetType().Name == "OfficeDiffView"));
                Check(Visible<BinaryDiffView>()?.Status == "ready", name);
            }
            foreach (var (oldName, newName) in new[] { ("legacy.doc", "review.docx"), ("legacy.xls", "review.xlsx") })
            {
                Drop(false, FileAt(oldName), FileAt(newName, true));
                Wait(() => view.GetVisualDescendants().Any(v => v.IsEffectivelyVisible && v.GetType().Name == "OfficeDiffView"));
                Check(Visible<BinaryDiffView>()?.Status == "ready", oldName + " to " + newName);
            }
            Pair("report.xlsx");
            Wait(() => view.GetVisualDescendants().OfType<ComboBox>().Any(c => c.IsEffectivelyVisible && c.Name == "OfficeScope"));
            view.GetVisualDescendants().OfType<ComboBox>().Single(c => c.IsEffectivelyVisible && c.Name == "OfficeScope").SelectedIndex = 2;
            ScrollBar Bar(string name) => view.GetVisualDescendants().OfType<ScrollBar>().Single(c => c.IsEffectivelyVisible && c.Name == name);
            Wait(() => view.GetVisualDescendants().OfType<ScrollBar>().Any(c => c.IsEffectivelyVisible && c.Name == "LeftVertical" && c.Maximum > 0));
            var oldV = Bar("LeftVertical");
            var newV = Bar("RightVertical");
            oldV.Value = 110;
            Check(newV.Value == 110, "left vertical controls right");
            newV.Value = 0;
            Check(oldV.Value == 0, "right vertical controls left");
            var actions = Find<StackPanel>("FileActions");
            var headers = Find<CompareSplitGrid>("FileHeaders");
            Check(actions.Bounds.Bottom <= headers.Bounds.Top && actions.GetVisualDescendants().OfType<Button>().Any(b => Equals(b.Content, "下一差异"))
                && actions.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains("修改") == true), "controls and counts above file cards");
            Check(Find<TextBlock>("LeftBytes").Text == new FileInfo(FileAt("report.xlsx")).Length.ToString("N0") + " 字节"
                && view.GetVisualDescendants().OfType<TextBlock>().Count(t => t.IsEffectivelyVisible && t.Text?.Contains("report.xlsx") == true) == 2,
                "bytes in headers and no duplicate title");
            var title = actions.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "OfficeTitle");
            var stats = actions.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "OfficeStatistics");
            double Middle(Control c) => c.TranslatePoint(new Point(0, c.Bounds.Height / 2), view).Value.Y;
            Check(title.Text.Contains("Excel") && Math.Abs(Middle(title) - Middle(stats)) < 2 &&
                title.Bounds.Right <= stats.Bounds.Left, "Excel title and statistics share one line");
            var choices = actions.GetVisualDescendants().OfType<ComboBox>().Where(c => c.IsEffectivelyVisible).ToArray();
            Check(choices.Length == 4 && choices.All(c => c is CompactComboBox && c.Bounds.Width <= 128) &&
                Find<ComboBox>("CompareMode").Bounds.Width < 110, "compact file and Office selectors");
            var divider = Visible<GridSplitter>();
            var oldSize = Bar("OfficeLeftScroll").ViewportSize;
            var pointer = new Avalonia.Input.Pointer(13, PointerType.Mouse, true);
            var start = divider.TranslatePoint(new Point(4, 40), window).Value;
            var end = start + new Vector(123, 0);
            divider.RaiseEvent(new PointerPressedEventArgs(divider, pointer, window, start, 1,
                new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, 1));
            divider.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, divider, pointer, window, end, 2,
                new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other), KeyModifiers.None));
            divider.RaiseEvent(new PointerReleasedEventArgs(divider, pointer, window, end, 3,
                new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
            pointer.Capture(null);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Check(headers.Ratio > .59, $"divider moved: {headers.Ratio} {divider.Bounds}");
            Check(Bar("OfficeLeftScroll").ViewportSize > oldSize && Bar("OfficeRightScroll").ViewportSize < oldSize &&
                Bar("OfficeLeftScroll").Maximum < Bar("OfficeRightScroll").Maximum, "split resizes both horizontal thumbs");
            if (output != null)
            {
                Find<TextBlock>("LeftFolder").Text = "A";
                Find<TextBlock>("RightFolder").Text = "B";
                window.UpdateLayout();
                using var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(1080, 610));
                bitmap.Render(view);
                bitmap.Save(Path.Combine(output, "split.png"));
            }
            Check(stats.Text.Contains("修改 3"), "picture and underlying cells remain independent after split");
            var sheets = choices.Single(c => c.Name == "OfficeSheets");
            sheets.SelectedIndex = 2;
            window.Width = 650;
            Wait(() => view.Bounds.Width < 690 && sheets.SelectedItem?.ToString().Contains("明细清单") == true &&
                sheets.Bounds.Width <= 128 && Math.Abs(Middle(title) - Middle(stats)) < 2);
            sheets.SelectedIndex = 0;
            window.Width = 1080;
            Wait(() => view.Bounds.Width > 1000);
            var centerDrop = (Find<TextBlock>("LeftBytes").Text, Find<TextBlock>("RightBytes").Text);
            dropX = 590;
            Drop(false, FileAt("review.xlsx"));
            dropX = null;
            Check(Find<TextBlock>("LeftBytes").Text != centerDrop.Item1 && Find<TextBlock>("RightBytes").Text == centerDrop.Item2,
                "replace keeps opposite size");
            var book = FileAt("report.xlsx");
            Drop(false, book, book);
            Wait(() => view.GetVisualDescendants().OfType<ComboBox>().Any(c => c.IsEffectivelyVisible && c.Name == "OfficeScope" && c.SelectedIndex == 2));
            Check(Visible<BinaryDiffView>()?.Status == "ready", "matching workbooks keep both sheets visible");
            var matching = view.GetVisualDescendants().OfType<Control>().Single(c => c.IsEffectivelyVisible && c.GetType().Name == "CanvasPane");
            matching.RaiseEvent(new PointerPressedEventArgs(matching, pointer, window,
                matching.TranslatePoint(new Point(205, 120), window).Value, 4,
                new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, 1));
            Check(view.GetVisualDescendants().OfType<SelectableTextBlock>().Count(t => t.IsEffectivelyVisible &&
                t.Inlines?.Text?.Contains("108 × 54") == true) == 2, "identical workbooks keep picture on both sides");
            Drop(false, FileAt("legacy.doc"), FileAt("review.xlsx", true));
            Binary();
            Wait(() => Find<TextBlock>("Notice").IsVisible);
            Check(Find<TextBlock>("Notice").Text.Contains("不兼容"), "incompatible formats show notice and hex");
            Pair("review.xlsx");
            Pair("firmware.bin");
            Drop(false, a, a);
            Wait(() => Current()?.Content is SourceGit.Models.NoOrEOLChange);
            Check(left.Content is AvaloniaEdit.TextEditor && right.Content is AvaloniaEdit.TextEditor, "equal text stays split");
            Click("RefreshPair");
            Wait(() => Current()?.Content is SourceGit.Models.NoOrEOLChange);
            Check(File.ReadAllBytes(a).SequenceEqual(original), "rapid replacement, equal files and refresh");
            var refresh = Find<Button>("RefreshPair");
            Drop(false, a, b);
            Text();
            File.WriteAllBytes(b, original);
            Click("RefreshPair");
            Wait(() => Current()?.Content is SourceGit.Models.NoOrEOLChange);
            Check(refresh.IsEnabled && refresh.Content is TextBlock { Text: "刷新" } &&
                refresh.Classes.Contains("dialog_confirm") && refresh.Classes.Contains("dialog_action") &&
                refresh.Bounds.Height == 28 && Find<Button>("ClearPair").IsEnabled,
                "dialog refresh button rereads both files without clearing selection");
            var empty = FileAt("empty.txt");
            var changing = FileAt("更新 文件.txt", true);
            var notice = Find<TextBlock>("Notice");
            File.WriteAllBytes(empty, []);
            File.WriteAllBytes(changing, []);
            Drop(false, empty, changing);
            Wait(() => Current()?.Content is SourceGit.Models.NoOrEOLChange);
            Check(left.Content is TextBlock && right.Content is TextBlock && notice.IsVisible, "both files empty");
            File.WriteAllText(changing, "新增一行");
            Click("RefreshPair");
            Text();
            Check(((VM.TextDiffContext)Current().Content).Data.AddedLines == 1, "empty to populated text");
            Click("SwapFiles");
            Text();
            Check(((VM.TextDiffContext)Current().Content).Data.DeletedLines == 1, "populated text to empty");
            File.Delete(changing);
            Click("RefreshPair");
            Wait(() => notice.IsVisible && notice.Text.Contains("无法读取"));
            Check(Current()?.Content == null && Find<TextBlock>("LeftBytes").Text == "", "deleted input clears stale result and size");
            File.WriteAllText(changing, "已恢复");
            using (var locked = File.Open(changing, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Click("RefreshPair");
                Wait(() => notice.IsVisible && notice.Text.Contains("无法读取"));
                Check(Current()?.Content == null && refresh.IsEnabled, "locked file warning permits retry");
            }
            Click("RefreshPair");
            Text();
            Check(!notice.IsVisible && ((VM.TextDiffContext)Current().Content).Data.Lines.Any(l => l.Content.Contains("已恢复")),
                "retry after file restored and unlocked");
            File.WriteAllText(changing, new string('\n', 100001));
            Click("RefreshPair");
            Binary();
            Check(notice.IsVisible && notice.Text.Contains("100,000"), "line limit falls back to hex");
            var bad = FileAt("invalid.png");
            File.WriteAllBytes(bad, [0, 1, 2, 3]);
            Drop(false, FileAt("a.png"), bad);
            Binary();
            Check(notice.IsVisible && notice.Text.Contains("图片解码失败"), "damaged image fallback");
            Find<ComboBox>("CompareMode").SelectedIndex = 1;
            Binary();
            Check(notice.IsVisible && notice.Text.Contains("无法作为文本"), "binary forced to text");
            Find<ComboBox>("CompareMode").SelectedIndex = 0;
            Click("ClearPair");
            Drop(false, changing);
            Wait(() => notice.IsVisible && notice.Text.Contains("100,000"));
            Check(left.Content is AvaloniaEdit.TextEditor && !right.IsVisible, "single file line limit");
            Click("ClearPair");
            Drop(true, bad);
            Click("ClearPair");
            Dispatcher.UIThread.RunJobs();
            Check(!notice.IsVisible && right.Content == null && left.Content == null, "clear cancels outstanding single preview");
            var longFile = FileAt("scroll.txt");
            File.WriteAllLines(longFile, Enumerable.Range(1, 220).Select(i => "Line " + i));
            Drop(false, longFile, longFile);
            Wait(() => left.GetVisualDescendants().OfType<ScrollViewer>().Any(s => s.Extent.Height > s.Viewport.Height));
            var oldViewer = left.GetVisualDescendants().OfType<ScrollViewer>().First();
            var newViewer = right.GetVisualDescendants().OfType<ScrollViewer>().First();
            oldViewer.Offset = new Vector(0, 150);
            Wait(() => newViewer.Offset.Y > 100);
            Check(oldViewer.Offset.Y == newViewer.Offset.Y, "equal text preview vertical sync");
            Click("ClearPair");
            Wait(() => Current() == null && Find<Button>("LeftDrop").IsEffectivelyVisible);
            Check(Find<Button>("ClearPair").Bounds.Bottom <= Find<Button>("SwapFiles").Bounds.Top &&
                Find<TextBlock>("LeftBytes").Text == "" && Find<TextBlock>("RightBytes").Text == "" &&
                !Find<Button>("ClearPair").IsEnabled && actions.Children.Count == 0, "clear above swap resets both panes");
        }
        finally { window.Close(); }
    }
}
