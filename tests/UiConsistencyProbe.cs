using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace SourceGit.Tests
{
    internal static class UiConsistencyProbe
    {
        public static async Task<int> RunAsync(string root, string report)
        {
            var checks = new List<string>();
            var ownsRoot = false;
            var environment = new[] { "GIT_CONFIG_GLOBAL", "GIT_CONFIG_SYSTEM", "GIT_CONFIG_NOSYSTEM", "GIT_CONFIG_COUNT" }
                .ToDictionary(key => key, Environment.GetEnvironmentVariable);
            void Check(string name, bool result)
            {
                if (!result) throw new InvalidOperationException(name);
                checks.Add(name);
            }
            async Task Reject(Func<Task> operation, string name)
            {
                var rejected = false;
                try { await operation(); } catch (Exception) { rejected = true; }
                Check(name, rejected);
            }
            try
            {
                if (Environment.GetEnvironmentVariable("CI") != "true" || !Path.IsPathFullyQualified(root) || Directory.Exists(root))
                    throw new InvalidOperationException("Use a new, isolated directory in CI for this probe.");
                Directory.CreateDirectory(root);
                ownsRoot = true;
                Native.OS.GitExecutable = Native.OS.FindGitExecutable();
                var retiredBlueName = System.Text.Encoding.ASCII.GetString(Convert.FromHexString("536F7572636554726565"));
                Check("early blue preferences migrate without exposing retired names", Models.TreeGitThemes.Normalize(retiredBlueName) == "Blue" && Models.TreeGitThemes.Normalize(retiredBlueName.ToLowerInvariant()) == "Blue");
                Check("current theme names retain their requested behavior", new[] { "Light", "Dark", "Blue", "Default" }.All(name => Models.TreeGitThemes.Normalize(name) == name) && Models.TreeGitThemes.Blue.Key.Equals("Blue"));
                Check("missing and unknown theme preferences keep the light fallback", Models.TreeGitThemes.Normalize(null) == "Light" && Models.TreeGitThemes.Normalize("invalid-theme") == "Light");
                var source = new List<Models.Change>
                {
                    new() { Path = "src/file10.txt", Index = Models.ChangeState.Modified, WorkTree = Models.ChangeState.None },
                    new() { Path = "src/file2.txt", Index = Models.ChangeState.None, WorkTree = Models.ChangeState.Modified },
                    new() { Path = "new/item.txt", WorkTree = Models.ChangeState.Untracked },
                    new() { Path = "src/conflict.txt", WorkTree = Models.ChangeState.Conflicted },
                    new() { Path = "src/type.txt", Index = Models.ChangeState.Added, WorkTree = Models.ChangeState.TypeChanged },
                    new() { Path = "src/removed.txt", WorkTree = Models.ChangeState.Deleted },
                };
                var original = source.ToArray();
                Check("path sorting retains natural numeric order", Models.ChangeListOptions.Apply(source, "file", 0, 0, false).Select(c => c.Path).SequenceEqual(new[] { "src/file2.txt", "src/file10.txt" }));
                Check("modified worktree filter ignores index-only modifications", Models.ChangeListOptions.Apply(source, "", 2, 0, false).Select(c => c.Path).SequenceEqual(new[] { "src/file2.txt", "src/type.txt" }));
                Check("staged status filter uses the index state", Models.ChangeListOptions.Apply(source, "", 2, 0, true).Single() == source[0]);
                Check("untracked filter never exposes staged files", Models.ChangeListOptions.Apply(source, "", 3, 0, true).Count == 0);
                Check("untracked filter finds only new files", Models.ChangeListOptions.Apply(source, "", 3, 0, false).Single() == source[2]);
                Check("conflict filter and case-insensitive path filter intersect", Models.ChangeListOptions.Apply(source, "SRC", 1, 0, false).Single() == source[3]);
                Check("empty filter result remains empty", Models.ChangeListOptions.Apply(source, "missing", 0, 0, false).Count == 0);
                Check("name sorting sorts by basename across directories", Models.ChangeListOptions.Apply(source, "", 0, 1, false).First() == source[3]);
                Check("filter and sort never mutate the original list", source.SequenceEqual(original));
                var sorted = Models.ChangeListOptions.Apply(source.Where(c => c.Path.StartsWith("src/")).ToList(), "", 0, 2, false);
                var tree = ViewModels.ChangeTreeNode.Build(sorted, new(), false, true);
                Check("tree keeps requested status ordering inside folders", tree.Single().Children.Select(n => n.Change).SequenceEqual(sorted));
                Check("tree depths remain correct", tree.Single().Depth == 0 && tree.Single().Children.All(n => n.Depth == 1));

                var global = Path.Combine(root, "global.gitconfig");
                var system = Path.Combine(root, "system.gitconfig");
                Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", global);
                Environment.SetEnvironmentVariable("GIT_CONFIG_SYSTEM", system);
                Environment.SetEnvironmentVariable("GIT_CONFIG_NOSYSTEM", null);
                Environment.SetEnvironmentVariable("GIT_CONFIG_COUNT", null);
                File.WriteAllText(system, "[user]\nname = System QA\n");
                File.WriteAllText(global, "# preserve this comment\n[user]\nname = Original QA\nemail = qa@example.invalid\n[core]\nautocrlf = input\n");
                var before = File.ReadAllBytes(global);
                var baseline = Commands.GlobalConfigEdit.ReadEffective();
                Check("global values override system values", baseline["user.name"] == "Original QA");
                using (var edit = await Commands.GlobalConfigEdit.PrepareAsync(new() { ["user.name"] = "Preview QA" }, baseline))
                    Check("preparation leaves the real file unchanged", File.ReadAllBytes(global).SequenceEqual(before));
                Check("disposing a draft leaves the real file unchanged", File.ReadAllBytes(global).SequenceEqual(before));
                Check("cancel removes its own lock", !File.Exists(global + ".lock"));
                using (var edit = await Commands.GlobalConfigEdit.PrepareAsync(new() { ["user.name"] = "保存 \"Quoted\" \\ Path\nNext" }, baseline)) edit.Commit();
                Check("save preserves Unicode quotes backslashes and newlines", Commands.GlobalConfigEdit.ReadEffective()["user.name"] == "保存 \"Quoted\" \\ Path\nNext");
                Check("save preserves comments and unrelated settings", File.ReadAllText(global).Contains("# preserve this comment") && Commands.GlobalConfigEdit.ReadEffective()["core.autocrlf"] == "input");

                baseline = Commands.GlobalConfigEdit.ReadEffective();
                File.WriteAllText(global + ".lock", "another Git process");
                await Reject(async () => { using var edit = await Commands.GlobalConfigEdit.PrepareAsync(new() { ["user.name"] = "Blocked" }, baseline); }, "existing Git lock rejects the save");
                Check("failed save preserves another process lock", File.ReadAllText(global + ".lock") == "another Git process");
                File.Delete(global + ".lock");
                before = File.ReadAllBytes(global);
                File.AppendAllText(global, "\n[user]\nname = External QA\n");
                await Reject(async () => { using var edit = await Commands.GlobalConfigEdit.PrepareAsync(new() { ["user.name"] = "Stale" }, baseline); }, "external changes to edited keys reject stale drafts");
                Check("stale draft never overwrites external changes", Commands.GlobalConfigEdit.ReadEffective()["user.name"] == "External QA");
                baseline = Commands.GlobalConfigEdit.ReadEffective();
                using (var edit = await Commands.GlobalConfigEdit.PrepareAsync(new() { ["user.name"] = "Prepared QA" }, baseline))
                {
                    File.AppendAllText(global, "\n[fetch]\nprune = true\n");
                    var changed = File.ReadAllBytes(global);
                    await Reject(() => { edit.Commit(); return Task.CompletedTask; }, "non-Git file edits after preparation reject replacement");
                    Check("commit failure preserves the external file", File.ReadAllBytes(global).SequenceEqual(changed));
                }
                Check("commit failure cleans its own lock", !File.Exists(global + ".lock"));
                baseline = Commands.GlobalConfigEdit.ReadEffective();
                using (var edit = await Commands.GlobalConfigEdit.PrepareAsync(new() { ["user.email"] = null }, baseline)) edit.Commit();
                Check("cleared fields remove only their own setting", !Commands.GlobalConfigEdit.ReadEffective().ContainsKey("user.email"));
                File.Delete(global);
                baseline = Commands.GlobalConfigEdit.ReadEffective();
                using (var edit = await Commands.GlobalConfigEdit.PrepareAsync(new() { ["user.email"] = "new@example.invalid" }, baseline)) edit.Commit();
                Check("save supports a previously missing global file", Commands.GlobalConfigEdit.ReadEffective()["user.email"] == "new@example.invalid");
                using (var edit = await Commands.GlobalConfigEdit.PrepareAsync(new(), new())) edit.Commit();
                Check("unchanged configuration needs no lock", !File.Exists(global + ".lock"));
                File.WriteAllText(global, "[fetch]\nprune\n[http]\nsslverify =\n");
                var booleans = Commands.GlobalConfigEdit.ReadEffective();
                Check("valueless true differs from an explicitly empty false value", booleans["fetch.prune"] == "true" && booleans["http.sslverify"].Length == 0);
                File.WriteAllText(Path.Combine(root, "included.gitconfig"), "[user]\nname = Included QA\n");
                File.WriteAllText(global, "[user]\nname = Main QA\n[include]\npath = included.gitconfig\n");
                baseline = Commands.GlobalConfigEdit.ReadEffective();
                before = File.ReadAllBytes(global);
                await Reject(async () => { using var edit = await Commands.GlobalConfigEdit.PrepareAsync(new() { ["user.name"] = "Invisible QA" }, baseline); }, "a later include cannot silently override a supposedly saved setting");
                Check("included configuration is preserved on rejected save", File.ReadAllBytes(global).SequenceEqual(before) && Commands.GlobalConfigEdit.ReadEffective()["user.name"] == "Included QA");
                File.WriteAllText(global, "[user]\nname = Atomic QA\n");
                baseline = Commands.GlobalConfigEdit.ReadEffective();
                before = File.ReadAllBytes(global);
                await Reject(async () => { using var edit = await Commands.GlobalConfigEdit.PrepareAsync(new() { ["user.name"] = "Partial QA", ["invalid"] = "bad key" }, baseline); }, "a failed second setting prevents partial configuration writes");
                Check("multi-setting failure preserves original bytes", File.ReadAllBytes(global).SequenceEqual(before));
                Check("all staged configuration copies are cleaned", !Directory.EnumerateFiles(root, ".treegit-settings-*").Any());
                File.WriteAllText(global, "[broken\n");
                var failedRead = false;
                try { Commands.GlobalConfigEdit.ReadEffective(); } catch { failedRead = true; }
                Check("malformed configuration is a read failure", failedRead);
                File.WriteAllText(global, "[user]\nname = Upstream QA\nemail = upstream@example.invalid\n");
                await Upstream24Checks.RunAsync(root, Check);
                var shaConverter = (Avalonia.Data.Converters.IValueConverter)Converters.StringConverters.ToFullAndShortSHA;
                foreach (var length in new[] { 40, 64 })
                {
                    var sha = new string('a', length);
                    Check("metadata SHA retains its full hash and spaced ten-character suffix for length " + length,
                        (string)shaConverter.Convert(sha, typeof(string), null, System.Globalization.CultureInfo.InvariantCulture) == sha + " [aaaaaaaaaa]");
                }
                Check("missing metadata SHA has no synthetic brackets", (string)shaConverter.Convert(null, typeof(string), null, System.Globalization.CultureInfo.InvariantCulture) == string.Empty);

                var clone = new ViewModels.Clone("probe") { Remote = "https://example.invalid/team/repo.git" };
                Check("HTTPS clone defaults to system authentication", !clone.UseSSH && clone.UseCredentialManager);
                clone.Remote = root;
                Check("local clones retain their original credential mode", !clone.UseCredentialManager);
                clone.Remote = "file:///demo/project.bundle";
                Check("bundle clones do not default to system authentication", !clone.UseCredentialManager);
                clone.Remote = "git://example.invalid/team/repo.git";
                Check("git protocol clones do not default to system authentication", !clone.UseCredentialManager);
                clone.Remote = "http://example.invalid/team/repo.git";
                Check("HTTP clone uses the system authentication default", clone.UseCredentialManager);
                clone.UseCredentialManager = false;
                clone.Remote = "git@example.invalid:team/repo.git";
                Check("SSH clone switches to key authentication", clone.UseSSH);
                clone.Remote = "https://example.invalid/team/repo.git";
                Check("switching back to HTTPS retains a manual opt-out", !clone.UseSSH && !clone.UseCredentialManager);
                Check("a new clone dialog restores the system authentication default", new ViewModels.Clone("probe").UseCredentialManager);

                var localText = Path.Combine(root, "local.txt");
                var localBytes = new byte[8193];
                Array.Fill(localBytes, (byte)'a');
                localBytes[^1] = (byte)'z';
                await File.WriteAllBytesAsync(localText, localBytes);
                var read = await Commands.WideTextPreview.ReadAsync(root, null, localText, null, 0, allowUnmarkedText: true);
                Check("local text retains the final partial block without extra capacity", read.SequenceEqual(localBytes));
                var metadata = new Models.DiffResult { OldHash = "a", NewHash = "b" };
                var same = Models.TextDiff.FromDecodedText("a\nb\n", "a\nb\n", 3, true, false, metadata);
                Check("equal text keeps metadata and the trailing empty line", same.IsDisplayOnly && same.Lines.Count == 0 &&
                    same.MaxLineNumber == 3 && same.OldHash == "a" && same.NewHash == "b");
                Check("empty text has zero lines", Models.TextDiff.FromDecodedText("", "", 3, false, false, metadata).MaxLineNumber == 0);

                var preferences = ViewModels.Preferences.Instance;
                var savedCheck = preferences.Check4UpdatesOnStartup;
                var savedTime = preferences.LastCheckUpdateTime;
                try
                {
                    preferences.Check4UpdatesOnStartup = true;
                    preferences.LastCheckUpdateTime = DateTimeOffset.Now.ToUnixTimeSeconds();
                    Check("enabled startup update checks run even after checking earlier today", preferences.ShouldCheck4UpdateOnStartup());
                    Check("every enabled startup checks again without a daily suppression", preferences.ShouldCheck4UpdateOnStartup());
                    preferences.Check4UpdatesOnStartup = false;
                    Check("disabled startup update checks stay disabled", !preferences.ShouldCheck4UpdateOnStartup());
                }
                finally { preferences.Check4UpdatesOnStartup = savedCheck; preferences.LastCheckUpdateTime = savedTime; }
                File.WriteAllText(report, JsonSerializer.Serialize(new { passed = checks.Count, checks }));
                return 0;
            }
            catch (Exception error)
            {
                File.WriteAllText(report, JsonSerializer.Serialize(new { passed = checks.Count, checks, error = error.ToString() }));
                return 1;
            }
            finally
            {
                foreach (var (name, value) in environment) Environment.SetEnvironmentVariable(name, value);
                if (ownsRoot && Directory.Exists(root))
                {
                    if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
                        throw new IOException("The owned probe root was replaced by a link.");
                    // Native Git objects are read-only on Windows. Do not follow links
                    // or change their targets while releasing this disposable fixture.
                    var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
                    foreach (var file in Directory.EnumerateFiles(root, "*", options))
                        File.SetAttributes(file, File.GetAttributes(file) & ~FileAttributes.ReadOnly);
                    Directory.Delete(root, true);
                }
            }
        }
    }
}
