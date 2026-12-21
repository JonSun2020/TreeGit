using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Data.Core.Plugins;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Media.Fonts;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;

namespace SourceGit
{
    public partial class App : Application
    {
        #region App Entry Point
        [STAThread]
        public static void Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--external-merge-tool")
            {
                Environment.Exit(args.Length == 6 ? Native.ExternalMergeSession.Run(args[1], args[2], args[3], args[4], args[5]) : 2);
                return;
            }
            if (args.Length == 2 && args[0] is "--apply-update" or "--recover-update")
            {
                Environment.Exit(Native.TreeGitUpdateInstaller.Run(args[1], args[0] == "--recover-update"));
                return;
            }
            Native.StartupTrace.Mark("main");
            if (args.Length > 1 && args[0] is "--credential-helper" or "--credential-fallback")
            {
                Environment.Exit(Native.RepositoryCredentials.RunHelper(args[1], promptOnly: args[0] == "--credential-fallback"));
                return;
            }
            if (OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("SOURCEGIT_LAUNCH_AS_ASKPASS") == "TRUE" &&
                Native.CredentialSession.IsValid(Native.CredentialSession.CurrentId) && args.Length > 0 && !args[0].StartsWith("--", StringComparison.Ordinal))
            {
                var answer = Native.CredentialSession.Request(new() { Action = "get", Prompt = args[0], Repo = Environment.GetEnvironmentVariable("SOURCEGIT_CREDENTIAL_SCOPE") });
                if (answer?.State == "submitted") { Console.Out.WriteLine(answer.Password); Environment.Exit(0); }
                else { Console.Error.WriteLine(Native.CredentialSession.CancelMarker); Environment.Exit(1); }
                return;
            }
            if (args.Length > 0 && args[0] == "--mcp")
            {
                if (Native.TreeGitUpdateInstaller.HasActiveUpdate(AppContext.BaseDirectory)) return;
                Environment.Exit(Automation.McpServer.RunAsync(args).GetAwaiter().GetResult());
                return;
            }
            if (Native.TreeGitUpdateInstaller.HandleBootstrap(args)) return;
            if (args.Length == 0 || args.Length == 1 && !args[0].StartsWith("--", StringComparison.Ordinal))
                Automation.McpServer.BeginDesktopStartup();
#if INTEGRATION_TESTS
            if (int.TryParse(Environment.GetEnvironmentVariable("TREEGIT_TEST_DESKTOP_STARTUP_DELAY_MS"), out var startupDelay) && startupDelay is > 0 and <= 5000)
                System.Threading.Thread.Sleep(startupDelay);
            if (args.Length > 0 && args[0].StartsWith("--integration-", StringComparison.Ordinal) && !Directory.Exists(Path.Combine(AppContext.BaseDirectory, "data")))
            {
                Console.Error.WriteLine("Integration tests require an isolated portable data directory next to the test executable.");
                Environment.Exit(64);
                return;
            }
#endif
            try { Native.OS.SetupBasicDirectories(); }
            catch (Exception error)
            {
                if (Native.TreeGitUpdateInstaller.BootstrapPlan == null) Native.UiStartup.Show(AppContext.BaseDirectory, false, error);
                Environment.Exit(1);
                return;
            }
            Native.StartupTrace.Mark("directories");
#if INTEGRATION_TESTS
            if (args.Length == 5 && args[0] == "--integration-external-tool")
            {
                Environment.Exit(Tests.ExternalToolProbe.RunAsync(args[1], args[2], args[3], args[4]).GetAwaiter().GetResult());
                return;
            }
            if (args.Length == 3 && args[0] == "--integration-ui-consistency")
            {
                Environment.Exit(Tests.UiConsistencyProbe.RunAsync(args[1], args[2]).GetAwaiter().GetResult());
                return;
            }
            if (args.Length == 2 && args[0] == "--integration-preferences-load")
            {
                Environment.Exit(Tests.PreferencesLoadProbe.Run(args[1]));
                return;
            }
            if (args.Length > 3 && args[0] == "--integration-command-pipes")
            {
                Environment.Exit(Tests.CommandPipeProbe.RunAsync(args[1], args[2], args[3]).GetAwaiter().GetResult());
                return;
            }
            if (args.Length > 2 && args[0] == "--integration-cancel-git")
            {
                Environment.Exit(Tests.ProcessCancellationProbe.RunGitAsync(args[1], args[2]).GetAwaiter().GetResult());
                return;
            }
            if (args.Length == 3 && args[0] == "--integration-cancel-read")
            {
                Environment.Exit(Tests.ProcessCancellationProbe.RunReadAsync(args[1], args[2]).GetAwaiter().GetResult());
                return;
            }
            if (args.Length > 4 && args[0] == "--integration-cancel-process")
            {
                Environment.Exit(Tests.ProcessCancellationProbe.Run(int.Parse(args[1]), int.Parse(args[2]), args[3], args[4]));
                return;
            }
            if (args.Length > 1 && args[0] == "--integration-graph-render")
            {
                Environment.Exit(Tests.GraphStyleProbe.Run(args[1]));
                return;
            }
            if (args.Length > 2 && args[0] == "--integration-auth-fetch")
            {
                Environment.Exit(Tests.UpstreamProbe.FetchAsync(args[1], args[2], args.Length > 3 ? args[3] : null, args.Length > 4 ? args[4] : null).GetAwaiter().GetResult());
                return;
            }
            if (args.Length > 2 && args[0] == "--integration-probe")
            {
                Environment.Exit(Tests.UpstreamProbe.RunAsync(args[1], args[2]).GetAwaiter().GetResult());
                return;
            }
#endif

            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            {
                Native.OS.LogException(e.ExceptionObject as Exception);
            };

            TaskScheduler.UnobservedTaskException += (_, e) =>
            {
                e.SetObserved();
            };

            try
            {
                if (TryLaunchAsRebaseTodoEditor(args, out int exitTodo))
                    Environment.Exit(exitTodo);
                else if (TryLaunchAsRebaseMessageEditor(args, out int exitMessage))
                    Environment.Exit(exitMessage);
                else
                {
                    if (!Native.UiStartup.IsComplete(AppContext.BaseDirectory))
                    {
                        if (Native.TreeGitUpdateInstaller.BootstrapPlan == null) Native.UiStartup.Show(AppContext.BaseDirectory, true);
                        Environment.Exit(1);
                        return;
                    }
                    ViewModels.Preferences.DeferDesktopServices =
                        Environment.GetEnvironmentVariable("SOURCEGIT_LAUNCH_AS_ASKPASS") != "TRUE" &&
                        (args.Length == 0 || args.Length == 1 && !args[0].StartsWith("--", StringComparison.Ordinal) || args[0] is "--updated" or "--file-compare");
                    BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
                }
            }
            catch (Exception ex)
            {
                try { Native.OS.LogException(ex); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                if (Native.TreeGitUpdateInstaller.BootstrapPlan == null) Native.UiStartup.Show(AppContext.BaseDirectory, !Native.UiStartup.IsComplete(AppContext.BaseDirectory), ex);
                Environment.Exit(1);
            }
            finally { Automation.McpServer.EndDesktopStartup(); }
        }

        public static AppBuilder BuildAvaloniaApp()
        {
            var builder = AppBuilder.Configure<App>();
            builder.UsePlatformDetect();
            builder.LogToTrace();
            // Windows uses the system UI families specified in Fonts.axaml.
            if (!OperatingSystem.IsWindows())
            {
                builder.WithInterFont();
                builder.With(new FontManagerOptions { DefaultFamilyName = "fonts:Inter#Inter" });
            }
            builder.ConfigureFonts(manager =>
            {
                var monospace = new EmbeddedFontCollection(
                    new Uri("fonts:SourceGit", UriKind.Absolute),
                    new Uri("avares://SourceGit/Resources/Fonts", UriKind.Absolute));
                manager.AddFontCollection(monospace);
            });

            Native.OS.SetupApp(builder);
            return builder;
        }
        #endregion

        #region Utility Functions
        public static async Task<bool> AskConfirmAsync(string message, Models.ConfirmButtonType buttonType = Models.ConfirmButtonType.OkCancel)
        {
            if (Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner })
            {
                var confirm = new Views.Confirm();
                confirm.SetData(message, buttonType);
                return await confirm.ShowDialog<bool>(owner);
            }

            return false;
        }

        public static async Task<Models.ConfirmEmptyCommitResult> AskConfirmEmptyCommitAsync(bool hasLocalChanges, bool hasSelectedUnstaged)
        {
            if (Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner })
            {
                var confirm = new Views.ConfirmEmptyCommit();
                confirm.TxtMessage.Text = Text(hasLocalChanges ? "ConfirmEmptyCommit.WithLocalChanges" : "ConfirmEmptyCommit.NoLocalChanges");
                confirm.BtnStageAllAndCommit.IsVisible = hasLocalChanges;
                confirm.BtnStageSelectedAndCommit.IsVisible = hasSelectedUnstaged;
                return await confirm.ShowDialog<Models.ConfirmEmptyCommitResult>(owner);
            }

            return Models.ConfirmEmptyCommitResult.Cancel;
        }

        public static void SetLocale(string localeKey)
        {
            var locale = Models.Locale.Supported.Find(x => x.Key.Equals(localeKey, StringComparison.OrdinalIgnoreCase));
            var finalLocaleKey = locale?.Key ?? "en_US";

            if (Current is not App app ||
                app.Resources[finalLocaleKey] is not ResourceDictionary targetLocale ||
                targetLocale == app._activeLocale)
                return;

            if (!app._localeTextCache.TryGetValue(finalLocaleKey, out var texts))
            {
                texts = targetLocale.Keys.OfType<string>().Where(key => key.StartsWith("Text.", StringComparison.Ordinal))
                    .ToDictionary(key => key, key => targetLocale[key] as string, StringComparer.Ordinal);
                app._localeTextCache.Add(finalLocaleKey, texts);
            }
            // Background Git operations also request localized messages. Publish
            // an immutable snapshot rather than enumerating UI dictionaries.
            System.Threading.Volatile.Write(ref app._activeTexts, texts);
            var localeIndex = app._activeLocale == null ? -1 : app.Resources.MergedDictionaries.IndexOf(app._activeLocale);
            if (localeIndex >= 0) app.Resources.MergedDictionaries[localeIndex] = targetLocale;
            else app.Resources.MergedDictionaries.Add(targetLocale);
            app._activeLocale = targetLocale;
            app._activeLocaleKey = finalLocaleKey;
            Models.LocalizedOption.RefreshAll();
            if (app._launcher != null)
                foreach (var page in app._launcher.Pages.ToArray())
                {
                    page.Popup?.RefreshLocalizedText();
                    if (page.LoadedRepository?.Histories is { } history)
                    {
                        // History can contain tens of thousands of commits;
                        // only search rows have localized branch captions.
                        foreach (var commit in history.SearchCommitContext?.Results ?? [])
                            commit.RefreshLocalizedText();
                        if (history.DetailContext is ViewModels.CommitDetail detail)
                            detail.RefreshLocalizedText();
                    }
                }
            LocaleChanged?.Invoke();
            if (app.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime localizedDesktop)
                foreach (var window in localizedDesktop.Windows)
                {
                    Views.DialogButtons.Apply(window);
                    window.InvalidateMeasure();
                    window.InvalidateArrange();
                    window.InvalidateVisual();
                    if (window is Views.ChromelessWindow themedWindow)
                        themedWindow.RepaintPopupBackground();
                }
        }

        private string _activeLocaleKey = "en_US";
        private Dictionary<string, string> _activeTexts;
        private readonly Dictionary<string, Dictionary<string, string>> _localeTextCache = new(StringComparer.Ordinal);
        public static string ActiveLocale => (Current as App)?._activeLocaleKey ?? "en_US";
        public static event Action LocaleChanged;

        public static Avalonia.Data.IBinding TextBinding(string key)
            => new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension($"Text.{key}");

        public static void BindText(AvaloniaObject target, AvaloniaProperty property, string key)
            => target.Bind(property, TextBinding(key));

        public static void SetTheme(string theme, string themeOverridesFile)
        {
            if (Current is not App app)
                return;

            // A theme applies a base palette and its primary branch color.
            // Recolor each loaded graph once after the complete change.
            using var paletteUpdate = Models.CommitGraph.DeferPaletteUpdates();
            theme = Models.TreeGitThemes.Normalize(theme);
            if (theme == "Default")
                app.RequestedThemeVariant = ThemeVariant.Default;
            else if (theme == "Blue")
                app.RequestedThemeVariant = Models.TreeGitThemes.Blue;
            else if (theme == "Dark")
                app.RequestedThemeVariant = ThemeVariant.Dark;
            else
                app.RequestedThemeVariant = ThemeVariant.Light;

            if (app._themeOverrides != null)
            {
                app.Resources.MergedDictionaries.Remove(app._themeOverrides);
                app._themeOverrides = null;
            }

            if (!string.IsNullOrEmpty(themeOverridesFile) && File.Exists(themeOverridesFile))
            {
                try
                {
                    var resDic = new ResourceDictionary();
                    using var stream = File.OpenRead(themeOverridesFile);
                    var overrides = JsonSerializer.Deserialize(stream, JsonCodeGen.Default.ThemeOverrides);
                    foreach (var kv in overrides.BasicColors)
                    {
                        if (kv.Key.Equals("SystemAccentColor", StringComparison.Ordinal))
                            resDic["SystemAccentColor"] = kv.Value;
                        else
                            resDic[$"Color.{kv.Key}"] = kv.Value;
                    }

                    if (overrides.GraphColors.Count > 0)
                        Models.CommitGraph.SetPens(overrides.GraphColors, overrides.GraphPenThickness);
                    else
                        Models.CommitGraph.SetDefaultPens(overrides.GraphPenThickness);

                    app.Resources.MergedDictionaries.Add(resDic);
                    app._themeOverrides = resDic;
                }
                catch
                {
                    // ignore
                }
            }
            else
            {
                Models.CommitGraph.SetDefaultPens();
            }
            app.UpdateGraphPrimaryColor();
        }

        private void UpdateGraphPrimaryColor()
        {
            if (Resources.TryGetResource("Color.TreeGit.GraphPrimary", ActualThemeVariant, out var value) && value is Color primary)
                Models.CommitGraph.SetPrimaryColor(primary);
        }

        public static void SetFonts(string defaultFont, string monospaceFont)
        {
            if (Current is not App app)
                return;

            if (app._fontsOverrides != null)
            {
                app.Resources.MergedDictionaries.Remove(app._fontsOverrides);
                app._fontsOverrides = null;
            }

            defaultFont = StringExtensions.FormatFontNames(defaultFont);
            monospaceFont = StringExtensions.FormatFontNames(monospaceFont);

            var resDic = new ResourceDictionary();
            if (!string.IsNullOrEmpty(defaultFont))
                resDic.Add("Fonts.Default", new FontFamily(defaultFont));

            if (string.IsNullOrEmpty(monospaceFont))
            {
                if (!string.IsNullOrEmpty(defaultFont))
                {
                    monospaceFont = $"fonts:SourceGit#JetBrains Mono NL,{defaultFont}";
                    resDic.Add("Fonts.Monospace", FontFamily.Parse(monospaceFont));
                }
            }
            else
            {
                if (!string.IsNullOrEmpty(defaultFont) && !monospaceFont.Contains(defaultFont, StringComparison.Ordinal))
                    monospaceFont = $"{monospaceFont},{defaultFont}";

                resDic.Add("Fonts.Monospace", FontFamily.Parse(monospaceFont));
            }

            if (resDic.Count > 0)
            {
                app.Resources.MergedDictionaries.Add(resDic);
                app._fontsOverrides = resDic;
            }
        }

        public static string Text(string key, params object[] args)
        {
            var snapshot = Current is App app ? System.Threading.Volatile.Read(ref app._activeTexts) : null;
            var fmt = snapshot != null ? snapshot.GetValueOrDefault($"Text.{key}") : Current?.FindResource($"Text.{key}") as string;
            if (fmt == null && key.StartsWith("TreeGit.Startup.", StringComparison.Ordinal))
                fmt = Models.Locale.BootstrapText(key);
            if (string.IsNullOrWhiteSpace(fmt))
                return $"Text.{key}";

            if (args == null || args.Length == 0)
                return fmt;

            return string.Format(fmt, args);
        }

        public static ViewModels.Launcher GetLauncher()
        {
            return Current is App app ? app._launcher : null;
        }

        public static void Quit(int exitCode)
        {
            if (Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                if (desktop.MainWindow is Views.Launcher { IsVisible: true } launcherWindow)
                {
                    if (GetLauncher()?.CanCloseAll() == false) return;
                    launcherWindow.Close();
                }
                else desktop.Shutdown(exitCode);
            }
            else
                Environment.Exit(exitCode);
        }
        #endregion

        #region Overrides
        public override void Initialize()
        {
            AvaloniaXamlLoader.Load(this);
            ActualThemeVariantChanged += (_, _) => UpdateGraphPrimaryColor();
            Native.StartupTrace.Mark("application-resources");

            var pref = ViewModels.Preferences.Instance;
            Native.StartupTrace.Mark("preferences");
            SetLocale(pref.Locale);
            SetTheme(pref.Theme, pref.ThemeOverrides);
            SetFonts(pref.DefaultFontFamily, pref.MonospaceFontFamily);
            Native.StartupTrace.Mark("theme-fonts");
        }

        public override void OnFrameworkInitializationCompleted()
        {
#if INTEGRATION_TESTS
            if (OperatingSystem.IsWindows() && Automation.LocalAuditHost.IsEnabled) Automation.LocalAuditHost.Initialize();
#endif
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
#if INTEGRATION_TESTS
                if (desktop.Args is ["--integration-update-ui", var archive, var output])
                {
                    Tests.UpdateUiProbe.Attach(desktop, archive, output);
                    base.OnFrameworkInitializationCompleted();
                    return;
                }
#endif
                BindingPlugins.DataValidators.RemoveAt(0);

                // Disable tooltip if window is not active.
                ToolTip.ToolTipOpeningEvent.AddClassHandler<Control>((c, e) =>
                {
                    var topLevel = TopLevel.GetTopLevel(c);
                    if (topLevel is not Window { IsActive: true })
                        e.Cancel = true;
                });

                if (desktop.Args is ["--file-compare"])
                {
                    desktop.MainWindow = new Views.FileCompareWindow();
                    return;
                }

                if (TryLaunchAsFileHistoryViewer(desktop))
                    return;

                if (TryLaunchAsBlameViewer(desktop))
                    return;

                if (TryLaunchAsCoreEditor(desktop))
                    return;

                if (TryLaunchAsAskpass(desktop))
                    return;

                TryLaunchAsNormal(desktop);
            }
        }
        #endregion

        #region Launch Ways
        private static bool TryLaunchAsRebaseTodoEditor(string[] args, out int exitCode)
        {
            exitCode = -1;

            if (args.Length <= 1 || !args[0].Equals("--rebase-todo-editor", StringComparison.Ordinal))
                return false;

            var file = args[1].Replace('\\', '/').Trim('\"').Trim();
            var filename = Path.GetFileName(file);
            if (!filename.Equals("git-rebase-todo", StringComparison.OrdinalIgnoreCase))
                return true;

            var dirInfo = new DirectoryInfo(Path.GetDirectoryName(file)!);
            if (!dirInfo.Exists || !dirInfo.Name.Equals("rebase-merge", StringComparison.Ordinal))
                return true;

            var jobsFile = Path.Combine(dirInfo.Parent!.FullName, "sourcegit.interactive_rebase");
            if (!File.Exists(jobsFile))
                return true;

            using var stream = File.OpenRead(jobsFile);
            var collection = JsonSerializer.Deserialize(stream, JsonCodeGen.Default.InteractiveRebaseJobCollection);
            collection.WriteTodoList(file);
            exitCode = 0;
            return true;
        }

        private static bool TryLaunchAsRebaseMessageEditor(string[] args, out int exitCode)
        {
            exitCode = -1;

            if (args.Length <= 1 || !args[0].Equals("--rebase-message-editor", StringComparison.Ordinal))
                return false;

            exitCode = 0;

            var file = args[1].Replace('\\', '/').Trim('\"').Trim();
            var filename = Path.GetFileName(file);
            if (!filename.Equals("COMMIT_EDITMSG", StringComparison.OrdinalIgnoreCase))
                return true;

            var gitDir = Path.GetDirectoryName(file)!;
            var overrideFile = Environment.GetEnvironmentVariable("TREEGIT_REBASE_MESSAGE_FILE");
            var overrideDirectory = Environment.GetEnvironmentVariable("TREEGIT_REBASE_MESSAGE_GIT_DIR");
            if (!string.IsNullOrEmpty(overrideFile) && !string.IsNullOrEmpty(overrideDirectory) && File.Exists(overrideFile) &&
                string.Equals(Path.GetFullPath(gitDir), Path.GetFullPath(overrideDirectory), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            {
                File.WriteAllText(file, File.ReadAllText(overrideFile));
                // One continue may reach later reword jobs. Only the current
                // commit should consume the message edited in the GUI.
                File.Delete(overrideFile);
                return true;
            }
            var origHeadFile = Path.Combine(gitDir, "rebase-merge", "orig-head");
            var ontoFile = Path.Combine(gitDir, "rebase-merge", "onto");
            var doneFile = Path.Combine(gitDir, "rebase-merge", "done");
            var jobsFile = Path.Combine(gitDir, "sourcegit.interactive_rebase");
            if (!File.Exists(ontoFile) || !File.Exists(origHeadFile) || !File.Exists(doneFile) || !File.Exists(jobsFile))
                return true;

            var origHead = File.ReadAllText(origHeadFile).Trim();
            var onto = File.ReadAllText(ontoFile).Trim();
            using var stream = File.OpenRead(jobsFile);
            var collection = JsonSerializer.Deserialize(stream, JsonCodeGen.Default.InteractiveRebaseJobCollection);
            if (collection.Onto.StartsWith(onto, StringComparison.OrdinalIgnoreCase) && collection.OrigHead.StartsWith(origHead, StringComparison.OrdinalIgnoreCase))
                collection.WriteCommitMessage(doneFile, file);

            return true;
        }

        private bool TryLaunchAsFileHistoryViewer(IClassicDesktopStyleApplicationLifetime desktop)
        {
            var args = desktop.Args;
            if (args is not { Length: > 1 } || !args[0].Equals("--history", StringComparison.Ordinal))
                return false;

            var fullPath = Path.GetFullPath(args[1].Replace('\\', '/').Trim('\"').Trim());
            var dir = Path.GetDirectoryName(fullPath);

            var test = new Commands.QueryRepositoryRootPath(dir).GetResult();
            if (!test.IsSuccess || string.IsNullOrEmpty(test.StdOut))
            {
                Console.Out.WriteLine(string.IsNullOrWhiteSpace(test.StdErr) ? $"'{args[1]}' is not in a valid git repository" : test.StdErr.Trim());
                desktop.Shutdown(-1);
                return true;
            }

            Native.OS.SetupExternalTools();
            Models.AvatarManager.Instance.Start();

            var repo = test.StdOut.Trim();
            var relativePath = Path.GetRelativePath(repo, fullPath).Replace('\\', '/');
            if (File.Exists(fullPath))
            {
                desktop.MainWindow = new Views.FileHistories()
                {
                    DataContext = new ViewModels.FileHistories(repo, relativePath)
                };
            }
            else if (Directory.Exists(fullPath))
            {
                desktop.MainWindow = new Views.DirHistories()
                {
                    DataContext = new ViewModels.DirHistories(repo, relativePath.TrimEnd('/'))
                };
            }
            else
            {
                Console.Out.WriteLine($"'{args[1]}' does not exist in repository: '{repo}'");
                desktop.Shutdown(-1);
            }

            return true;
        }

        private bool TryLaunchAsBlameViewer(IClassicDesktopStyleApplicationLifetime desktop)
        {
            var args = desktop.Args;
            if (args is not { Length: > 1 } || !args[0].Equals("--blame", StringComparison.Ordinal))
                return false;

            var file = Path.GetFullPath(args[1].Replace('\\', '/').Trim('\"').Trim());
            var dir = Path.GetDirectoryName(file);

            var test = new Commands.QueryRepositoryRootPath(dir).GetResult();
            if (!test.IsSuccess || string.IsNullOrEmpty(test.StdOut))
            {
                Console.Out.WriteLine(string.IsNullOrWhiteSpace(test.StdErr) ? $"'{args[1]}' is not in a valid git repository" : test.StdErr.Trim());
                desktop.Shutdown(-1);
                return true;
            }

            var repo = test.StdOut.Trim();
            var head = new Commands.QuerySingleCommit(repo, "HEAD").GetResult();
            if (head == null)
            {
                Console.Out.WriteLine($"{repo} has no commits!");
                desktop.Shutdown(-1);
                return true;
            }

            var relFile = Path.GetRelativePath(repo, file);
            var viewer = new Views.Blame()
            {
                DataContext = new ViewModels.Blame(repo, relFile, head)
            };
            desktop.MainWindow = viewer;
            return true;
        }

        private bool TryLaunchAsCoreEditor(IClassicDesktopStyleApplicationLifetime desktop)
        {
            var args = desktop.Args;
            if (args is not { Length: > 1 } || !args[0].Equals("--core-editor", StringComparison.Ordinal))
                return false;

            var file = args[1].Replace('\\', '/').Trim('\"').Trim();
            if (!File.Exists(file))
            {
                desktop.Shutdown(-1);
                return true;
            }

            var editor = new Views.CommitMessageEditor();
            editor.AsStandalone(file);
            desktop.MainWindow = editor;
            return true;
        }

        private bool TryLaunchAsAskpass(IClassicDesktopStyleApplicationLifetime desktop)
        {
            var launchAsAskpass = Environment.GetEnvironmentVariable("SOURCEGIT_LAUNCH_AS_ASKPASS");
            if (launchAsAskpass is not "TRUE")
                return false;

            var args = desktop.Args;
            if (args?.Length > 0)
            {
                if (args.Length == 2 && args[0] == "--credential-session" && Native.CredentialSession.IsValid(args[1]))
                {
                    var request = JsonSerializer.Deserialize(Console.In.ReadToEnd(), Native.CredentialDialogJson.Default.CredentialDialogMessage);
                    _ = new Views.CredentialSessionHost(desktop, args[1], request);
                    return true;
                }
                var askpass = new Views.Askpass();
                if (args[0] == "--credential-prompt")
                {
                    using var request = JsonDocument.Parse(Console.In.ReadToEnd());
                    var data = request.RootElement;
                    askpass.ConfigureCredentials(data.GetProperty("repo").GetString(), data.GetProperty("remote").GetString(),
                        data.TryGetProperty("username", out var username) ? username.GetString() : null,
                        data.TryGetProperty("retry", out var retry) && retry.GetBoolean());
                }
                else
                {
                    askpass.TxtDescription.Text = args[0];
                    if (args[0].StartsWith("Username", StringComparison.OrdinalIgnoreCase))
                    {
                        askpass.TxtPassphrase.PasswordChar = '\0';
                        askpass.ToggleShowPassword.IsVisible = false;
                    }
                }
                desktop.MainWindow = askpass;
                return true;
            }

            return false;
        }

        private void TryLaunchAsNormal(IClassicDesktopStyleApplicationLifetime desktop)
        {
            Native.StartupTrace.Mark("framework");
            _ipcChannel = new Models.IpcChannel();
            if (!_ipcChannel.IsFirstInstance)
            {
                var arg = desktop.Args is { Length: > 0 } ? desktop.Args[0] : string.Empty;
                if (!string.IsNullOrEmpty(arg))
                {
                    arg = arg.Replace('\\', '/').TrimEnd('/').Trim('\"').Trim();
                    if (arg.Length > 0 && !Path.IsPathFullyQualified(arg))
                        arg = Path.GetFullPath(arg);
                }

                _ipcChannel.SendToFirstInstance(arg);
                Environment.Exit(0);
                return;
            }

            var ready = false;
            var pending = new Queue<string>();
            void OpenWhenReady(string path)
            {
                if (string.IsNullOrEmpty(path)) return;
                if (ready) _launcher.TryOpenRepositoryFromPath(path);
                else pending.Enqueue(path);
            }

            if (this.TryGetFeature<IActivatableLifetime>() is { } activatable)
                activatable.Activated += (_, e) =>
                {
                    if (e is FileActivatedEventArgs { Files: { Count: > 0 } } files)
                        OpenWhenReady(files.Files[0].Path.LocalPath);
                };

            string startupRepo = null;
            Native.StartupTrace.Mark("startup-services");
            if (desktop.Args is { Length: 1 })
            {
                var arg = desktop.Args[0].Replace('\\', '/').TrimEnd('/').Trim('\"').Trim();
                if (Directory.Exists(arg))
                    startupRepo = arg;
            }

            var pref = ViewModels.Preferences.Instance;
            var savedGitMode = pref.UseBundledGit;
            var savedGitPath = pref.GitInstallPath;
            Views.Launcher main = null;
            var stage = "Workspace";
            IProgress<string> progress = new Progress<string>(reported =>
            {
                stage = reported;
                if (!ready && main?.IsVisible == true) main.ShowStartupStage(stage);
            });
            // Probe Git on a worker while the main thread builds and renders the window.
            var startupServices = Task.Run(() =>
            {
                if (ViewModels.Preferences.DeferDesktopServices)
                    pref.PrepareDesktopServices(progress.Report);
                Models.AvatarManager.Instance.Start();
            });

            _launcher = new ViewModels.Launcher();
            Native.StartupTrace.Mark("launcher-model");
            main = new Views.Launcher { DataContext = _launcher };
            desktop.MainWindow = main;
            main.ShowStartupStage(stage);
#if INTEGRATION_TESTS
            Automation.UiLayoutProbe.AttachPointerTrace(main);
#endif
            Native.StartupTrace.Mark("launcher-window");
            main.Opened += async (_, _) =>
            {
                try { await startupServices; }
                catch (Exception error)
                {
                    Native.OS.LogException(error);
                    if (main.IsVisible) Models.Notification.Send(string.Empty, App.Text("TreeGit.Startup.SettingsFailed"), true);
                }
                if (!main.IsVisible) return;
                if (startupRepo != null || _launcher.ActivePage?.Node.IsRepository == true)
                    main.ShowStartupStage("Repositories");
                try { await _launcher.LoadStartupRepositoryAsync(startupRepo); }
                catch (Exception error)
                {
                    Native.OS.LogException(error);
                    if (main.IsVisible) Models.Notification.Send(string.Empty, App.Text("Repository.OpenFailed"), true);
                }
                if (!main.IsVisible) return;
                pref.SetCanModify();
                var updatePlan = Native.TreeGitUpdateInstaller.BootstrapPlan;
                if (updatePlan != null)
                {
                    var useBundled = Native.OS.IsUsingBundledGit;
                    var gitAvailable = !string.IsNullOrEmpty(Native.OS.GitVersionString);
                    if ((updatePlan.EnableBundledGit && (!gitAvailable || !useBundled)) ||
                        (updatePlan.RequiresSystemGit && (!gitAvailable || useBundled)))
                    {
                        desktop.Shutdown(1);
                        return;
                    }
                }
                else if (savedGitMode != pref.UseBundledGit || savedGitPath != pref.GitInstallPath) pref.SaveDetectedGit();
                ready = true;
                main.FinishStartup();
                Native.StartupTrace.Mark("startup-ready", true);
                Automation.GuiBridge.Start();
                Automation.McpServer.EndDesktopStartup();
                if (string.IsNullOrEmpty(Native.OS.GitVersionString))
                    Models.Notification.Send(string.Empty, App.Text("NotConfigured"), true);
                if (pref.LoadRecovery != 0)
                    Models.Notification.Send(string.Empty, App.Text(pref.LoadRecovery == 1 ? "PreferenceRecovery.Backup" : "PreferenceRecovery.Readonly"), true);
                while (pending.TryDequeue(out var path)) OpenWhenReady(path);
                if (Native.TreeGitUpdateInstaller.BootstrapPlan != null) OpenUpdater(bootstrap: true);
                else
                {
                    _ = ReportUpdateResultAsync();
#if !DISABLE_UPDATE_DETECTION
                    if (pref.ShouldCheck4UpdateOnStartup()) Check4Update();
#endif
                }
                try { await _launcher.LoadDeferredRepositoriesAsync(main.ShowBackgroundLoading); }
                finally { if (main.IsVisible) main.FinishStartup(); }
            };
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            // Fix macOS crash when quiting from Dock
            if (OperatingSystem.IsMacOS())
            {
                desktop.ShutdownRequested += (_, e) =>
                {
                    e.Cancel = true;
                    Dispatcher.UIThread.Post(() => Quit(0));
                };
            }

            desktop.Exit += (_, _) =>
            {
                _startupUpdateCancellation.Cancel();
                Automation.GuiBridge.Stop();
                _ipcChannel?.Dispose();
                _ipcChannel = null;
            };

            _ipcChannel.MessageReceived += repo =>
            {
                Dispatcher.UIThread.Invoke(() =>
                {
                    OpenWhenReady(repo);
                    if (desktop.MainWindow is Views.Launcher main)
                        main.BringToTop();
                });
            };


        }
        #endregion

        #region Check for Updates
        private void Check4Update(bool manually = false)
        {
            if (manually)
            {
                _startupUpdateCancellation.Cancel();
                OpenUpdater();
                return;
            }

            if (_launcher != null)
                _launcher.NewVersion = null;

            Task.Run(async () =>
            {
                try
                {
                    // Check quietly after the first window has had time to render.
                    await Task.Delay(1000, _startupUpdateCancellation.Token);
                    if (Native.TreeGitUpdateInstaller.IsApplying || _updateWindow != null) return;
                    using var updater = new Native.TreeGitUpdater(AppContext.BaseDirectory);
                    using var timeout = System.Threading.CancellationTokenSource.CreateLinkedTokenSource(_startupUpdateCancellation.Token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(20));
                    var ver = await updater.CheckAsync(timeout.Token);
                    if (ver == null)
                        return;

                    if (_launcher != null)
                    {
                        if (!ver.IsNewVersion || ver.TagName == ViewModels.Preferences.Instance.IgnoreUpdateTag)
                            return;

                        Dispatcher.UIThread.Post(() =>
                        {
                            if (_startupUpdateCancellation.IsCancellationRequested || _launcher == null) return;
                            _launcher.NewVersion = ver;
                            if (_updateWindow == null) OpenUpdater(release: ver);
                        });
                    }
                }
                catch { } // Automatic checks stay quiet when the update service is unavailable.
            });
        }

        internal static bool RequireGitForOperation()
        {
            if (TryFindUsableGit()) return true;
            NotifyGitUnavailable();
            return false;
        }

        private static bool TryFindUsableGit()
        {
            var preferences = ViewModels.Preferences.Instance;
            if (preferences.IsGitConfigured()) return true;
            if (!OperatingSystem.IsWindows()) return false;

            // Git may have been installed after TreeGit started or while the
            // repair prompt was open. Discover it before requesting a download.
            if (Native.GitExecutableLocator.FindInstalledWindowsGitWithVersion() is not { } installed) return false;
            Native.OS.SetGitExecutable(installed.Path, installed);
            if (!preferences.UseBundledGit)
            {
                preferences.GitInstallPath = installed.Path;
                Dispatcher.UIThread.Post(preferences.SaveDetectedGit);
            }
            return preferences.IsGitConfigured();
        }

        internal static void NotifyGitUnavailable()
        {
            if (Current is not App app) return;
            if (!OperatingSystem.IsWindows())
            {
                Models.Notification.Send(string.Empty, Text("NotConfigured"), true);
                return;
            }
            Dispatcher.UIThread.Post(async () =>
            {
                if (app._repairPromptOpen || Native.TreeGitUpdateInstaller.IsApplying || TryFindUsableGit()) return;
                app._repairPromptOpen = true;
                try
                {
                    if (await AskConfirmAsync(Text("TreeGit.Git.MissingRepair"), Models.ConfirmButtonType.YesNo) &&
                        !TryFindUsableGit())
                        app.OpenUpdater(repairGit: true);
                }
                finally { app._repairPromptOpen = false; }
            });
        }

        private void OpenUpdater(bool bootstrap = false, Models.Version release = null, bool repairGit = false)
        {
            Dispatcher.UIThread.Post(async () =>
            {
                if (release != null && _startupUpdateCancellation.IsCancellationRequested) return;
                if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner }) return;
                if (_updateWindow != null)
                {
                    _updateWindow.Present(owner);
                    if (repairGit && _updateWindow.DataContext is ViewModels.SelfUpdate openModel)
                        await openModel.RepairGitAsync();
                    return;
                }
                foreach (var existing in ((IClassicDesktopStyleApplicationLifetime)ApplicationLifetime).Windows)
                    if (existing is Views.SelfUpdate { IsVisible: true } existingUpdate) { existingUpdate.Activate(); return; }
                var model = new ViewModels.SelfUpdate();
                var window = new Views.SelfUpdate { DataContext = model };
                _updateWindow = window;
                window.Closed += (_, _) => { if (_updateWindow == window) _updateWindow = null; };
                window.Present(owner);
                await (bootstrap ? model.FinishBootstrapAsync() : repairGit ? model.RepairGitAsync() : model.CheckAsync(release));
                if (bootstrap) await ReportUpdateResultAsync();
            });
        }

        private async Task ReportUpdateResultAsync()
        {
            await Task.Delay(500);
            var result = await Task.Run(() => Native.TreeGitUpdateInstaller.TakeResult(AppContext.BaseDirectory));
            if (result is { } status && status.Version == Models.TreeGitRelease.Version)
            {
                if (status.State == "Committed" && Native.TreeGitUpdateInstaller.BootstrapPlan?.EnableBundledGit == true)
                {
                    ViewModels.Preferences.Instance.UseBundledGit = true;
                    ViewModels.Preferences.Instance.SaveDetectedGit();
                }
                Models.Notification.Send(string.Empty, App.Text(status.State == "Committed" ? "SelfUpdate.Flow.Updated" : "SelfUpdate.Flow.Restored", status.Version), status.State != "Committed");
            }
            _ = Task.Run(async () =>
            {
                await Task.Delay(5000);
                Native.TreeGitUpdateInstaller.Cleanup(AppContext.BaseDirectory);
            });
        }

        public static void ShowNotSupported()
        {
            Dispatcher.UIThread.Post(async () =>
            {
                if (Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner })
                    await new Views.Alert().ShowAsync(owner, "暂未支持", false);
            });
        }
        #endregion

        private Models.IpcChannel _ipcChannel = null;
        private Views.SelfUpdate _updateWindow;
        private bool _repairPromptOpen;
        internal Views.SelfUpdate UpdateWindow => _updateWindow;
        private readonly System.Threading.CancellationTokenSource _startupUpdateCancellation = new();
        private ViewModels.Launcher _launcher = null;
        private ResourceDictionary _activeLocale = null;
        private ResourceDictionary _themeOverrides = null;
        private ResourceDictionary _fontsOverrides = null;
    }
}
