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
        ListBox List() => Controls<ListBox>().Single();
        string Row(int index) => List().Items[index].ToString();
        try
        {
            foreach (var (old, current, a, b) in new[] { ("HEAD^", "HEAD", "一", "二"), ("HEAD", "", "二", "三"), ("", (string)null, "三", "四") })
            {
                Load(old: old, current: current);
                Wait(() => Controls<ListBox>().Length > 0);
                Check(List().ItemCount == 2 && Row(0).Contains("参数" + a) && Row(0).Contains("参数" + b) &&
                    Row(1).Contains("R1C1"), $"Word {a} → {b}, table, unchanged filtered");
            }
            Check(Controls<TextBlock>().Any(t => t.Bounds.Width > 280 && t.Text?.Contains("R1C1") == true), "side-by-side layout");
            Capture("word");
            Click("下一差异");
            Check(List().SelectedIndex == 1, "next");
            Click("上一差异");
            Check(List().SelectedIndex == 0, "previous");
            Controls<CheckBox>().Single().IsChecked = false;
            Check(List().ItemCount == 3, "context");
            Click("十六进制");
            Wait(() => Controls<ListBox>().Length == 0);
            Click("文档差异");
            Wait(() => Controls<ListBox>().Length == 1);
            Check(List().ItemCount == 3, "hex round trip");
            Load("demo.xlsx");
            Wait(() => Controls<ListBox>().Length > 0);
            Check(List().ItemCount == 4 && Row(0).Contains("A2") && Row(1).Contains("AA10") && Row(1).Contains("内容2"), "Excel address order and strings");
            Check(Row(2).Contains("A1+2") && Row(3).Contains("After = 3"), "formula and saved value separate");
            Capture("excel");
            Controls<ComboBox>().Single().SelectedIndex = 2;
            Check(List().ItemCount == 2 && Row(0).Contains("汇总"), "sheet filter");

            void Warning(string file, string reason)
            {
                Load(file);
                Wait(() => Has(reason) && Has("十六进制对比"));
                Check(Has("变更后") && Has("十六进制对比") && Controls<ListBox>().Length == 0, reason);
            }
            Load("bad-old.docx");
            Wait(() => Has("损坏") && Has("十六进制对比"));
            Check(Has("变更前"), "old side diagnostic");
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
