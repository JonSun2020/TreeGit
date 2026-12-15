using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;

namespace SourceGit.ViewModels
{
    public partial class DiffContext : ObservableObject
    {
        public IDiffViewSettings Settings { get; }
        internal Models.DiffOption Option => _option;
        public string Title
        {
            get;
        }

        public string OldSource => IsFilePair ? App.Text("Diff.Source.Old", Path.GetFileName(_option.OrgPath)) : App.Text("Diff.Source.Old", _option.BinaryOldPath == "/dev/null" ? App.Text("Diff.Source.Empty") :
            _option.BinaryOldRevision == _option.BinaryNewRevision + "^" ? App.Text("Diff.Source.Parent") : DescribeRevision(_option.BinaryOldRevision));
        public string NewSource => IsFilePair ? App.Text("Diff.Source.New", Path.GetFileName(_option.Path)) : App.Text("Diff.Source.New", DescribeRevision(_option.BinaryNewRevision));
        public string SourceDescription => OldSource + " → " + NewSource;
        private static string DescribeRevision(string revision)
        {
            if (revision == null) return App.Text("Diff.Source.WorkingTree");
            if (revision.Length == 0) return App.Text("Diff.Source.Index");
            if (revision == Models.EmptyTreeHash.Guess(revision)) return App.Text("Diff.Source.Empty");
            if (revision == "HEAD") return App.Text("Diff.Source.Head");
            if (revision.Length > 10 && revision.All(Uri.IsHexDigit)) return App.Text("Diff.Source.Commit", revision[..10]);
            return revision;
        }

        public int OldMode
        {
            get => _oldMode;
            private set => SetProperty(ref _oldMode, value);
        }

        public int NewMode
        {
            get => _newMode;
            private set => SetProperty(ref _newMode, value);
        }

        public bool IsTextDiff
        {
            get => _isTextDiff;
            private set => SetProperty(ref _isTextDiff, value);
        }

        public bool IsIgnoreWhitespaceVisible
        {
            get => _isIgnoreWhitespaceVisible;
            private set => SetProperty(ref _isIgnoreWhitespaceVisible, value);
        }

        public object Content
        {
            get => _content;
            private set
            {
                if (SetProperty(ref _content, value)) OnPropertyChanged(nameof(CanChooseEncoding));
            }
        }
        public bool CanChooseEncoding => Content is TextDiffContext or Models.NoOrEOLChange ||
            (_fileMode == FileCompareMode.Text && Content is Models.BinaryDiff);
        public int DisplayEncodingIndex
        {
            get => _displayEncodingIndex;
            set
            {
                if (IsFilePair)
                {
                    if (SetProperty(ref _displayEncodingIndex, value)) LoadContent();
                    return;
                }
                Preferences.Instance.SetFileEncodingIndex(_repo, _option.Path, value);
                RefreshDisplayEncoding();
            }
        }

        internal void RefreshDisplayEncoding()
        {
            if (IsFilePair) return;
            if (SetProperty(ref _displayEncodingIndex, Preferences.Instance.GetFileEncodingIndex(_repo, _option.Path), nameof(DisplayEncodingIndex)))
                CheckSettings();
        }

        public Models.DiffContextOption ContextOption
        {
            get => _contextOption;
            set
            {
                if (value == null) return;
                if (IsFilePair)
                {
                    if (SetProperty(ref _contextOption, value)) LoadContent();
                    return;
                }
                Preferences.Instance.SetDiffContextOption(_repo, _standalone, value);
                RefreshContextOption();
            }
        }

        private int ContextLines => ContextOption.Lines == 0 ? EntireFileLines : ContextOption.Lines;

        public DiffContext(string repo, Models.DiffOption option, DiffContext previous = null, bool standalone = false)
        {
            Settings = standalone ? Preferences.Instance.StandaloneDiffSettings ??= new() : Preferences.Instance;
            _repo = repo;
            _option = option;
            _standalone = standalone;
            _contextOption = Preferences.Instance.GetDiffContextOption(repo, standalone);
            _displayEncodingIndex = Preferences.Instance.GetFileEncodingIndex(_repo, _option.Path);

            if (previous != null && string.Equals(previous._repo, repo, StringComparison.Ordinal) &&
                previous._option.ToString() == option.ToString())
            {
                _isTextDiff = previous._isTextDiff;
                _isIgnoreWhitespaceVisible = previous._isIgnoreWhitespaceVisible;
                _content = previous._content;
                _oldMode = previous._oldMode;
                _newMode = previous._newMode;
                _info = previous._info;
            }

            if (string.IsNullOrEmpty(_option.OrgPath) || _option.OrgPath == "/dev/null")
                Title = Native.OS.FormatLocalPath(_option.Path);
            else
                Title = $"{Native.OS.FormatLocalPath(_option.OrgPath)} → {Native.OS.FormatLocalPath(_option.Path)}";

            LoadContent();
        }

        internal bool RefreshContextOption()
        {
            if (IsFilePair) return false;
            var option = Preferences.Instance.GetDiffContextOption(_repo, _standalone);
            if (!SetProperty(ref _contextOption, option, nameof(ContextOption))) return false;
            if (_info != null && !IsTextDiff && Content is not Models.NoOrEOLChange) return false;

            LoadContent();
            return true;
        }

        public void OpenExternalMergeTool()
        {
            if (!IsFilePair) new Commands.DiffTool(_repo, _option).Open();
        }

        public void OpenReadOnlyComparison()
        {
            if (!IsFilePair) App.OpenInternalComparison(_repo, _option, allowChanges: false);
        }

        internal void Reload() => LoadContent(force: true);

        public void RefreshLocalizedText()
        {
            OnPropertyChanged(nameof(OldSource));
            OnPropertyChanged(nameof(NewSource));
            OnPropertyChanged(nameof(SourceDescription));
        }

        public void CheckSettings()
        {
            if (RefreshContextOption()) return;
            var options = GetReadOptions();
            var reading = Volatile.Read(ref _loadCancellation) != null;
            if (_info == null || _info.Options.CodePage != options.CodePage ||
                (reading && _requestedOptions != options) ||
                ((Content is TextDiffContext or Models.NoOrEOLChange) && _info.Options != options))
            {
                LoadContent(options);
                return;
            }

            if (Content is TextDiffContext ctx && ctx.IsSideBySide() != Settings.UseSideBySideDiff && !ctx.Data.IsNewOrDeletedFile)
                Content = ctx.SwitchMode();
        }

        private ReadOptions GetReadOptions() => new(ContextLines, Models.DisplayEncoding.CodePage(DisplayEncodingIndex),
            Settings.IgnoreWhitespaceChangesInDiff, Settings.IgnoreCRAtEOLInDiff);

        private void LoadContent(bool force = false) => LoadContent(GetReadOptions(), force);

        private void LoadContent(ReadOptions options, bool force = false)
        {
            // Opening the panel and applying settings can both ask for the
            // same diff before its first result has reached the UI thread.
            if (!force && _requestedOptions == options && Volatile.Read(ref _loadCancellation) != null)
                return;

            CancelLoad();
            var loadVersion = Volatile.Read(ref _loadVersion);
            if (_option.Path.EndsWith('/'))
            {
                LoadCompletion = Task.CompletedTask;
                OldMode = 0;
                NewMode = 160000;
                IsTextDiff = false;
                IsIgnoreWhitespaceVisible = false;
                Content = null;
                _info = null;
                return;
            }

            var load = new CancellationTokenSource();
            var token = load.Token;
            _requestedOptions = options;
            _loadCancellation = load;
            LoadCompletion = Task.Run(async () =>
            {
                try { await ReadContentAsync(loadVersion, options, token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch (Exception error) { Native.OS.LogException(error); }
                finally
                {
                    if (Interlocked.CompareExchange(ref _loadCancellation, null, load) == load) load.Dispose();
                }
            });
        }

        internal Task LoadCompletion { get; private set; } = Task.CompletedTask;

        internal void CancelLoad()
        {
            Interlocked.Increment(ref _loadVersion);
            if (Interlocked.Exchange(ref _loadCancellation, null) is { } load)
                _ = CancelAndDisposeAsync(load);
        }

        private static async Task CancelAndDisposeAsync(CancellationTokenSource source)
        {
            try { await source.CancelAsync().ConfigureAwait(false); }
            finally { source.Dispose(); }
        }

        private async Task ReadContentAsync(int loadVersion, ReadOptions options, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (IsFilePair)
            {
                await ReadFilePairAsync(loadVersion, options, token).ConfigureAwait(false);
                return;
            }
            var (numLines, codePage, ignoreWhitespace, ignoreCRAtEOL) = options;

            var command = new Commands.Diff(_repo, _option, numLines, ignoreWhitespace, ignoreCRAtEOL, codePage) { CancellationToken = token };
            var latest = await command.ReadAsync()
                .ConfigureAwait(false);

            var info = new Info(_option.ToString(), options, latest.OldHash, latest.NewHash, latest.OldMode, latest.NewMode);
            if (info == _info)
                return;

            object rs = null;
            if ((codePage == 0 && latest.IsBinary || Models.DisplayEncoding.IsWide(codePage)) && ImageSource.GetDecoder(_option.Path) == Models.ImageDecoder.None)
            {
                var decoded = await TryWideDiffAsync(latest, codePage, numLines, ignoreWhitespace, ignoreCRAtEOL, token).ConfigureAwait(false);
                if (decoded != null)
                {
                    latest.TextDiff = decoded.Lines.Count > 0 ? decoded : null;
                    latest.IsBinary = false;
                }
            }
            // A truncated document can look like plain text to Git. Keep the diagnostic
            // and byte fallback in that case, without interpreting LFS pointers as documents.
            if (!latest.IsSubmoduleChange && latest.LFSDiff == null && Models.OfficeComparison.Supports(_option.Path) &&
                (latest.IsBinary || latest.TextDiff != null || latest.OldMode != latest.NewMode))
            {
                rs = await CreateBinaryDiffAsync().ConfigureAwait(false);
            }
            else if (latest.TextDiff is { } textDiff)
            {
                rs = textDiff;
            }
            else if (latest.LFSDiff is { } lfs)
            {
                var imgDecoder = ImageSource.GetDecoder(_option.Path);
                if (imgDecoder != Models.ImageDecoder.None)
                    rs = new LFSImageDiff(_repo, lfs, imgDecoder);
                else
                    rs = lfs;
            }
            else if (latest.IsBinary)
            {
                var imgDecoder = ImageSource.GetDecoder(_option.Path);
                if (imgDecoder != Models.ImageDecoder.None)
                    rs = await CreateImageDiffAsync(imgDecoder, token).ConfigureAwait(false);
                else
                    rs = await CreateBinaryDiffAsync().ConfigureAwait(false);
            }
            else if (latest.IsSubmoduleChange)
            {
                rs = await CreateSubmoduleDiffAsync(latest.OldHash, latest.NewHash, token).ConfigureAwait(false);
            }
            else if (IsEmptyFileHash(latest.OldHash) || IsEmptyFileHash(latest.NewHash))
            {
                rs = new Models.EmptyFile();
            }
            else
            {
                rs = new Models.NoOrEOLChange();
            }

            await PublishAsync(loadVersion, latest, info, rs, token).ConfigureAwait(false);
        }

        private async Task PublishAsync(int loadVersion, Models.DiffResult latest, Info info, object rs, CancellationToken token)
        {
            var unpublishedImage = rs as Models.ImageDiff;
            try
            {
                token.ThrowIfCancellationRequested();
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (loadVersion != Volatile.Read(ref _loadVersion)) return;
                    OldMode = latest.OldMode;
                    NewMode = latest.NewMode;

                    if (rs is Models.TextDiff cur)
                    {
                        IsTextDiff = true;
                        IsIgnoreWhitespaceVisible = true;

                        var option = cur.IsDisplayOnly ? _option.AsDisplayOnly() : _option;
                        if (Settings.UseSideBySideDiff && !cur.IsNewOrDeletedFile)
                            Content = new TwoSideTextDiff(option, cur, _content as TextDiffContext);
                        else
                            Content = new CombinedTextDiff(option, cur, _content as TextDiffContext);
                    }
                    else
                    {
                        IsTextDiff = false;
                        IsIgnoreWhitespaceVisible = (rs is Models.NoOrEOLChange);
                        unpublishedImage = null;
                        Content = rs;
                    }

                    // Publish the cache identity with its content on the UI
                    // thread. A newly selected context must never inherit a
                    // completed identity while the matching content is pending.
                    _info = info;
                });
            }
            finally
            {
                unpublishedImage?.Old?.Dispose();
                unpublishedImage?.New?.Dispose();
            }
        }

        private async Task<Models.ImageDiff> CreateImageDiffAsync(Models.ImageDecoder decoder, CancellationToken token)
        {
            Task<ImageSource> ReadSide(string revision, string path)
            {
                token.ThrowIfCancellationRequested();
                if (path == "/dev/null")
                    return Task.FromResult(new ImageSource(null, 0));
                return revision == null
                    ? ImageSource.FromFileAsync(Path.Combine(_repo, path), decoder, token)
                    : ImageSource.FromRevisionAsync(_repo, revision, path, decoder, token);
            }

            var oldImage = await ReadSide(_option.BinaryOldRevision, _option.BinaryOldPath).ConfigureAwait(false);
            try
            {
                var newImage = await ReadSide(_option.BinaryNewRevision, _option.BinaryNewPath).ConfigureAwait(false);
                return new Models.ImageDiff
                {
                    Old = oldImage.Bitmap,
                    New = newImage.Bitmap,
                    OldFileSize = oldImage.Size,
                    NewFileSize = newImage.Size,
                };
            }
            catch
            {
                oldImage.Bitmap?.Dispose();
                throw;
            }
        }

        private async Task<Models.TextDiff> TryWideDiffAsync(Models.DiffResult result, int codePage, int context, bool ignoreSpace, bool ignoreCR, CancellationToken token)
        {
            try
            {
                var oldRead = Commands.WideTextPreview.ReadAsync(_repo, _option.BinaryOldRevision, _option.BinaryOldPath, result.OldHash, codePage, token);
                var newRead = Commands.WideTextPreview.ReadAsync(_repo, _option.BinaryNewRevision, _option.BinaryNewPath, result.NewHash, codePage, token);
                await Task.WhenAll(oldRead, newRead).ConfigureAwait(false);
                var old = await oldRead.ConfigureAwait(false);
                var current = await newRead.ConfigureAwait(false);
                if (codePage == 0)
                {
                    if (Models.DisplayEncoding.HeaderCodePage(old) == 0 && Models.DisplayEncoding.HeaderCodePage(current) == 0) return null;
                    // One marked text revision is enough to read the other as a possible UTF-8 or GB2312 revision.
                    old ??= await Commands.WideTextPreview.ReadAsync(_repo, _option.BinaryOldRevision, _option.BinaryOldPath, result.OldHash, 0, token, allowUnmarkedText: true).ConfigureAwait(false);
                    current ??= await Commands.WideTextPreview.ReadAsync(_repo, _option.BinaryNewRevision, _option.BinaryNewPath, result.NewHash, 0, token, allowUnmarkedText: true).ConfigureAwait(false);
                }
                if (old == null || current == null) return null;
                var before = Models.DisplayEncoding.Decode(old, codePage);
                var after = Models.DisplayEncoding.Decode(current, codePage);
                if (!Models.DisplayEncoding.IsReadableText(before) || !Models.DisplayEncoding.IsReadableText(after) ||
                    before.AsSpan().Count('\n') + after.AsSpan().Count('\n') > 100000) return null;
                return Models.TextDiff.FromDecodedText(before, after, context, ignoreSpace, ignoreCR, result);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        }

        private Task<Models.BinaryDiff> CreateBinaryDiffAsync()
        {
            return Task.FromResult(new Models.BinaryDiff
            {
                Repository = _repo,
                OldFilePath = _option.BinaryOldPath,
                FilePath = _option.BinaryNewPath,
                OldRevision = _option.BinaryOldRevision,
                NewRevision = _option.BinaryNewRevision,
            });
        }

        private async Task<Models.SubmoduleDiff> CreateSubmoduleDiffAsync(string oldRevision, string newRevision, CancellationToken token)
        {
            var submoduleDiff = new Models.SubmoduleDiff();
            var submoduleRoot = $"{_repo}/{_option.Path}".Replace('\\', '/').TrimEnd('/');
            submoduleDiff.FullPath = submoduleRoot;

            if (IsValidSubmoduleHash(oldRevision))
                submoduleDiff.Old = await new Commands.QuerySubmoduleRevision(submoduleRoot, oldRevision) { CancellationToken = token }
                    .GetResultAsync()
                    .ConfigureAwait(false);

            if (IsValidSubmoduleHash(newRevision))
                submoduleDiff.New = await new Commands.QuerySubmoduleRevision(submoduleRoot, newRevision) { CancellationToken = token }
                    .GetResultAsync()
                    .ConfigureAwait(false);

            return submoduleDiff;
        }

        private bool IsValidSubmoduleHash(string hash)
        {
            for (int i = 0; i < hash.Length; i++)
            {
                if (hash[i] != '0')
                    return true;
            }

            return false;
        }

        private bool IsEmptyFileHash(string hash)
        {
            if (string.IsNullOrEmpty(hash))
                return false;

            if (hash.Length == 40)
                return hash.Equals(Models.EmptyFile.SHA1, StringComparison.Ordinal);

            if (hash.Length == 64)
                return hash.Equals(Models.EmptyFile.SHA256, StringComparison.Ordinal);

            return false;
        }

        private readonly record struct ReadOptions(int ContextLines, int CodePage, bool IgnoreWhitespace, bool IgnoreCRAtEOL);

        private sealed record Info(string Argument, ReadOptions Options, string OldHash, string NewHash, int OldMode, int NewMode);

        private const int EntireFileLines = 999999999;
        private readonly string _repo;
        private readonly Models.DiffOption _option = null;
        private readonly bool _standalone;
        private int _oldMode = 0;
        private int _newMode = 0;
        private Models.DiffContextOption _contextOption;
        private bool _isTextDiff = false;
        private bool _isIgnoreWhitespaceVisible = true;
        private object _content = null;
        private Info _info = null;
        private int _loadVersion;
        private int _displayEncodingIndex;
        private ReadOptions _requestedOptions;
        private CancellationTokenSource _loadCancellation;
    }
}
