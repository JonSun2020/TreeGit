using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SourceGit.Models;
using SourceGit.Views;

// The companion Python runner supplies a temporary Git repo, synthetic files and independent settings.
internal static class OfficeDiffProbe
{
    private static int _passed;
    private static void Check(bool valid, string test)
    {
        if (!valid) throw new Exception(test);
        Console.WriteLine($"PASS {++_passed} {test}");
    }

    [STAThread]
    public static void Main(string[] args)
    {
        var repo = args[2];
        AppBuilder.Configure<Application>().UsePlatformDetect()
            .ConfigureFonts(manager => manager.AddFontCollection(new Avalonia.Media.Fonts.EmbeddedFontCollection(
                new Uri("fonts:SourceGit"), new Uri("avares://SourceGit/Resources/Fonts"))))
            .SetupWithoutStarting();
        Application.Current.Styles.Add(new Avalonia.Themes.Fluent.FluentTheme());
        Application.Current.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
        var theme = new Avalonia.Markup.Xaml.Styling.ResourceInclude(new Uri("avares://SourceGit/"))
            { Source = new Uri("avares://SourceGit/Resources/Themes.axaml") };
        Application.Current.Resources.MergedDictionaries.Add(theme);
        foreach (var entry in XDocument.Load(args[1]).Root.Elements().Where(e => e.Name.LocalName == "String"))
        {
            var key = entry.Attributes().Single(a => a.Name.LocalName == "Key").Value;
            Application.Current.Resources[key] = entry.Value;
        }
        SourceGit.Native.OS.GitExecutable = args[0];
        var view = new BinaryDiffView();
        var window = new Window { Width = 920, Height = 560, ShowInTaskbar = false, ShowActivated = false, Opacity = 0, Content = view };
        window.Show();
        T[] Controls<T>() where T : Control => view.GetVisualDescendants().OfType<T>().Where(t => t.IsEffectivelyVisible).ToArray();
        bool Has(string text) => Controls<TextBlock>().Any(t => t.Text?.Contains(text) == true);
        void Wait(Func<bool> condition)
        {
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < 12000)
            {
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                if (condition()) return;
                Thread.Sleep(15);
            }
            throw new Exception("Timeout " + view.Status + " " + string.Join("|", Controls<TextBlock>().Select(t => t.Text)));
        }
        void Capture(string name)
        {
            var output = Environment.GetEnvironmentVariable("TREEGIT_OFFICE_PREVIEW");
            if (string.IsNullOrEmpty(output)) return;
            using var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(920, 560));
            bitmap.Render(view);
            bitmap.Save(Path.Combine(output, name + ".png"));
        }
        void Load(string file = "demo.docx", string old = "", string current = null) =>
            view.DataContext = new BinaryDiff { Repository = repo, FilePath = file, OldFilePath = file, OldRevision = old, NewRevision = current };
        void Click(string label) => Controls<Button>().Single(b => Equals(b.Content, label))
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        ComboBox Choice(string name) => Controls<ComboBox>().Single(c => c.Name == name);
        ListBox List() => Controls<ListBox>().Single();
        string Row(int index) => List().Items[index].ToString();
        try
        {
            foreach (var (old, current, a, b) in new[] { ("HEAD^", "HEAD", "一", "二"), ("HEAD", "", "二", "三"), ("", (string)null, "三", "四") })
            {
                Load(old: old, current: current);
                Wait(() => Controls<ListBox>().Length > 0);
                Check(List().ItemCount == 3 && Row(1).Contains("固定"), "default Word context");
                Choice("OfficeScope").SelectedIndex = 0;
                Check(List().ItemCount == 2 && Row(0).Contains("参数" + a) && Row(0).Contains("参数" + b) &&
                    Row(1).Contains("R1C1"), $"Word {a} → {b}, table, unchanged filtered");
            }
            Check(Controls<TextBlock>().Any(t => t.Bounds.Width > 280 && t.Text?.Contains("R1C1") == true), "side-by-side layout");
            Capture("word");
            Click("下一差异");
            Check(List().SelectedIndex == 1, "next");
            Click("上一差异");
            Check(List().SelectedIndex == 0, "previous");
            Choice("OfficeScope").SelectedIndex = 2;
            Check(List().ItemCount == 3, "context");
            Click("十六进制");
            Wait(() => Controls<ListBox>().Length == 0);
            Click("文档差异");
            Wait(() => Controls<ListBox>().Length == 1);
            Check(List().ItemCount == 3, "hex round trip");
            void Table()
            {
                Wait(() => Controls<Grid>().Any(g => g.Name == "OfficeSheetGrid"));
                Check(Choice("OfficeLayout").SelectedIndex == 0, "default table layout");
            }
            void ShowList()
            {
                Choice("OfficeLayout").SelectedIndex = 1;
                Wait(() => Controls<ListBox>().Length == 1);
            }
            Load("demo.xlsx");
            Table();
            Capture("multi");
            ShowList();
            Check(List().ItemCount == 4 && Row(0).Contains("A2") && Row(1).Contains("AA10") && Row(1).Contains("内容2"), "Excel address order and strings");
            Check(Row(2).Contains("A1+2") && Row(3).Contains("After = 3"), "formula and saved value separate");
            Capture("excel");
            Choice("OfficeSheets").SelectedIndex = 2;
            Check(List().ItemCount == 2 && Row(0).Contains("汇总"), "sheet filter");

            Choice("OfficeFilter").SelectedIndex = 2;
            Choice("OfficeScope").SelectedIndex = 0;
            Check(List().ItemCount == 1 && Row(0).Contains("A1+2"), "formula filter");
            Load("context.docx");
            Wait(() => Controls<ListBox>().Length == 1);
            Check(List().ItemCount == 7 && Row(0).Contains("04") && Row(6).Contains("10"), "three paragraphs each side");
            Capture("context");
            Choice("OfficeScope").SelectedIndex = 2;
            Check(List().ItemCount == 13 && List().SelectedIndex == 6, "all paragraphs keep selection");
            Load("rows.xlsx");
            Table();
            Check(Has("B7"), "table selected address");
            Capture("table");
            ShowList();
            Check(List().ItemCount == 14 && Row(0).Contains("P-04") && Row(12).Contains("P-10"), "three Excel rows each side");
            Load("align.xlsx");
            Table();
            Choice("OfficeScope").SelectedIndex = 2;
            for (var i = 0; i < 4; i++) Click("下一差异");
            Check(Has("元件7") && Has("加粗"), "format inspection keeps cell value");
            Click("下一差异");
            Check(Has("C8") && Has("D9"), "paired table coordinates");
            Wait(() => Has("D9"));
            Capture("table-aligned");
            ShowList();
            Choice("OfficeScope").SelectedIndex = 0;
            Wait(() => List().ItemCount > 0);
            Check(List().ItemCount == 6 && Row(0).Contains("备注") && Row(1).Contains("P-NEW"), "inserted row and column aligned");
            Check(Row(5).Contains("C8 → D9") && Row(5).Contains("After = 9"), "shifted edit keeps both addresses");
            Check(Has("新增 4") && Has("修改 2"), "change statistics");
            Capture("aligned");
            Choice("OfficeFilter").SelectedIndex = 3;
            Check(List().ItemCount == 1 && Row(0).Contains("B8 → C9"), "Excel font filter");
            Load("wide.xlsx");
            Table();
            Choice("OfficeScope").SelectedIndex = 2;
            Wait(() => Has("A1"));
            Click("下一差异");
            Wait(() => Has("AD24"));
            var scrolls = Controls<Avalonia.Controls.Primitives.ScrollBar>().Where(s => s.Maximum > 0).ToArray();
            Check(scrolls.Length >= 2 && scrolls.Count(s => s.Value > 0) >= 2, "wide table shared horizontal and vertical offsets");
            Capture("wide");
            Click("上一差异");
            Check(Has("A1") && scrolls.All(s => s.Value == 0), "first cell restores scroll offsets");
            Load("details.docx");
            Wait(() => Controls<ListBox>().Length == 1);
            Choice("OfficeScope").SelectedIndex = 0;
            Check(List().ItemCount == 2 && Row(0).Contains("Format") && Row(1).Contains("Picture"), "Word style and image");
            Wait(() => Controls<Image>().Count(img => img.Source != null) == 2);
            Check(Controls<Image>().Count(img => img.Source != null) == 2, "embedded previews");
            Check(Controls<TextBlock>().Any(t => t.Inlines?.OfType<Avalonia.Controls.Documents.Run>()
                .Any(r => r.Text?.Contains("加粗") == true) == true), "localized formatting");
            Capture("pictures");
            Choice("OfficeFilter").SelectedIndex = 2;
            Check(List().ItemCount == 1 && Row(0).Contains("Picture"), "picture filter");

            Load("moves.docx");
            Wait(() => Controls<ListBox>().Length == 1);
            Choice("OfficeScope").SelectedIndex = 0;
            Check(List().ItemCount == 2 && Has("新增 1") && Has("删除 1"), "image addition and removal");
            Load("ranges.docx");
            Wait(() => Controls<ListBox>().Length == 1);
            Check(List().ItemCount == 17 && Row(9).Contains("Gap"), "merge overlapping contexts and mark disjoint ranges");
            Click("下一差异");
            Click("下一差异");
            Check(List().SelectedIndex == 13 && Row(13).Contains("24!"), "skip context and gaps");

            Load("review.docx");
            Wait(() => Controls<ListBox>().Length == 1);
            Choice("OfficeScope").SelectedIndex = 0;
            Check(List().ItemCount == 4, "Word review content and details");
            Capture("review");
            Choice("OfficeFilter").SelectedIndex = 4;
            Check(List().ItemCount == 1 && Row(0).Contains("复核通过"), "Word comment text");
            Choice("OfficeFilter").SelectedIndex = 5;
            Check(List().ItemCount == 1 && Row(0).Contains("Demo") && Row(0).Contains("初稿"), "revision text and author");
            Choice("OfficeFilter").SelectedIndex = 6;
            Check(List().ItemCount == 1 && Row(0).Contains("x+2"), "math object");
            Load("review.xlsx");
            Table();
            Choice("OfficeFilter").SelectedIndex = 4;
            Check(Has("复核通过") && Has("A1"), "Excel comment at address");
            ShowList();
            Choice("OfficeScope").SelectedIndex = 0;
            Choice("OfficeFilter").SelectedIndex = 5;
            Check(List().ItemCount == 1 && Row(0).Contains("chart1.xml") && Row(0).Contains("SHA-256"), "chart digest change");
            Load("legacy.doc");
            Wait(() => Controls<ListBox>().Length == 1);
            Check(Has("仅比较正文") && List().ItemCount == 2 && Row(1).Contains("目标值 25"), "legacy Word Unicode piece");
            Capture("legacy-word");
            Load("legacy.xls");
            Table();
            Check(Has("公式摘要") && Has("B1"), "BIFF8 preview scope");
            Capture("legacy-excel");
            ShowList();
            Check(List().ItemCount == 5 && Row(0).Contains("目标") && Row(1).Contains("After = 25") &&
                Row(2).Contains("After = 25"), "BIFF8 SST, NUMBER and RK");

            Check(Row(3).Contains("BIFF8") && Row(4).Contains("After = 25"), "BIFF8 formula and cached value");
            Load("thread.xlsx");
            Table();
            Choice("OfficeFilter").SelectedIndex = 4;
            Check(Has("Demo") && Has("新回复") && Has("A1"), "threaded comments");

            void Warning(string file, string reason)
            {
                Load(file);
                Wait(() => Has(reason) && Has("十六进制对比"));
                Check(Has("变更后") && Has("十六进制对比") && Controls<ListBox>().Length == 0, reason);
            }
            Load("bad-old.docx");
            Wait(() => Has("损坏") && Has("十六进制对比"));
            Check(Has("变更前"), "old side diagnostic");
            Warning("locked.doc", "加密标记");
            Warning("broken.docx", "损坏");
            Warning("empty.xlsx", "0 字节");
            Warning("encrypted.docx", "加密标记");
            Capture("warning");
            Warning("truncated.docx", "损坏");
            Warning("limit.docx", "24 MiB");
            Warning("long.docx", "65,536");
            Warning("large.xlsx", "32 MiB");
            Load();
            Wait(() => Controls<ListBox>().Length == 1);
            Check(!Has("预览上限") && Row(0).Contains("参数四"), "warning cleared");
            Load("deleted.docx");
            Wait(() => Controls<ListBox>().Length == 1);
            Check(List().ItemCount == 3 && !Has("文件为空") && Row(0).Contains("参数三"), "deleted file is not an empty file");
            Load("demo.xlsx");
            Load("demo.docx", "HEAD^", "HEAD");
            Wait(() => Controls<ListBox>().Length == 1);
            Check(Row(0).Contains("参数一") && Row(0).Contains("参数二"), "rapid switch");
        }
        finally { window.Close(); }
        Wait(() => Directory.GetDirectories(repo, "TreeGit-binary-*").Length == 0);
        Check(true, "snapshots released");
    }
}
