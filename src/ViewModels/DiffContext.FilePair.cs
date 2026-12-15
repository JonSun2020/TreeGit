using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using SourceGit.Models;

namespace SourceGit.ViewModels
{
    internal enum FileCompareMode { Auto, Text, Hex }

    public partial class DiffContext
    {
        private readonly FileCompareMode? _fileMode;
        internal bool IsFilePair => _fileMode.HasValue;
        internal string FileNotice { get; private set; }

        internal DiffContext(string left, string right, FileCompareMode mode, DiffViewSettings settings)
        {
            _fileMode = mode;
            _repo = string.Empty;
            _option = new Models.DiffOption(left, right);
            _standalone = true;
            _contextOption = Models.DiffContextOption.Supported[^1];
            Settings = settings;
            Title = Path.GetFileName(left) + " → " + Path.GetFileName(right);
            LoadContent();
        }

        internal void CloseFilePair()
        {
            if (!IsFilePair) return;
            CancelLoad();
            if (Content is Models.ImageDiff image)
            {
                Content = null;
                image.Old?.Dispose();
                image.New?.Dispose();
            }
        }

        private async Task ReadFilePairAsync(int version, ReadOptions options, CancellationToken token)
        {
            var result = new Models.DiffResult();
            string notice = null;
            object preview;
            try
            {
                preview = await ReadAsync().ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                notice = "FileCompare.Unreadable";
                preview = null;
            }
            var info = new Info(Title, options, "", "", 0, 0);
            await PublishAsync(version, result, info, preview, token).ConfigureAwait(false);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (version != Volatile.Read(ref _loadVersion)) return;
                FileNotice = notice;
                OnPropertyChanged(nameof(FileNotice));
            });

            async Task<object> ReadAsync()
            {
                var left = _option.OrgPath;
                var right = _option.Path;
                var a = new FileInfo(left);
                var b = new FileInfo(right);
                if (!a.Exists || !b.Exists) throw new FileNotFoundException();
                if (_fileMode == FileCompareMode.Hex) return Bytes();
                if (_fileMode == FileCompareMode.Auto)
                {
                    var oldOffice = OfficeFamily(left);
                    var newOffice = OfficeFamily(right);
                    if (oldOffice != 0 || newOffice != 0)
                    {
                        if (oldOffice == newOffice) return Bytes(office: true);
                        notice = "FileCompare.Mixed";
                        return Bytes();
                    }

                    var oldDecoder = ImageSource.GetDecoder(left);
                    var newDecoder = ImageSource.GetDecoder(right);
                    if (oldDecoder != ImageDecoder.None || newDecoder != ImageDecoder.None)
                    {
                        if (oldDecoder == ImageDecoder.None || newDecoder == ImageDecoder.None)
                        {
                            notice = "FileCompare.Mixed";
                            return Bytes();
                        }
                        var oldImage = await ImageSource.FromFileAsync(left, oldDecoder, token).ConfigureAwait(false);
                        try
                        {
                            var newImage = await ImageSource.FromFileAsync(right, newDecoder, token).ConfigureAwait(false);
                            if (oldImage.Bitmap != null && newImage.Bitmap != null)
                                return new Models.ImageDiff
                                {
                                    Old = oldImage.Bitmap, New = newImage.Bitmap,
                                    OldFileSize = oldImage.Size, NewFileSize = newImage.Size,
                                };
                            newImage.Bitmap?.Dispose();
                        }
                        catch
                        {
                            oldImage.Bitmap?.Dispose();
                            throw;
                        }
                        oldImage.Bitmap?.Dispose();
                        notice = "FileCompare.BadImage";
                        return Bytes();
                    }
                }

                var codePage = options.CodePage;
                var before = await ReadTextAsync(left, _fileMode.Value, codePage, token, key => notice = key).ConfigureAwait(false);
                var after = before == null ? null : await ReadTextAsync(right, _fileMode.Value, codePage, token, key => notice = key).ConfigureAwait(false);
                if (before == null || after == null)
                {
                    if (_fileMode == FileCompareMode.Text && notice == null) notice = "FileCompare.NotText";
                    return Bytes();
                }
                token.ThrowIfCancellationRequested();
                var text = Models.TextDiff.FromDecodedText(before, after, options.ContextLines,
                    options.IgnoreWhitespace, options.IgnoreCRAtEOL, result);
                if (text.Lines.Count == 0) return new NoOrEOLChange { LeftText = before, RightText = after };
                Highlight(text, token);
                return text;

                Models.BinaryDiff Bytes(bool office = false) => new()
                {
                    IsFilePair = true, SkipOffice = !office, OldRevision = null, NewRevision = null,
                    OldFilePath = left, FilePath = right,
                };
            }

            static int OfficeFamily(string file) => Path.GetExtension(file).ToLowerInvariant() switch
            {
                ".doc" or ".docx" => 1,
                ".xls" or ".xlsx" => 2,
                _ => 0,
            };
        }

        internal static async Task<string> ReadTextAsync(string file, FileCompareMode mode, int codePage, CancellationToken token, Action<string> warn)
        {
            if (new FileInfo(file).Length > 8 * 1024 * 1024)
            {
                warn("FileCompare.Large");
                return null;
            }
            var bytes = await Commands.WideTextPreview.ReadAsync("", null, file, null, codePage, token,
                allowUnmarkedText: true).ConfigureAwait(false);
            if (bytes == null) return null;
            var decoded = Models.DisplayEncoding.Decode(bytes, codePage);
            if (!Models.DisplayEncoding.IsReadableText(decoded)) return null;
            if (codePage == 0 && mode == FileCompareMode.Auto && decoded.Contains('\uFFFD'))
            {
                warn("FileCompare.Encoding");
                return null;
            }
            if (decoded.AsSpan().Count('\n') > 100000)
            {
                warn("FileCompare.Large");
                return null;
            }
            return decoded;
        }

        private static void Highlight(Models.TextDiff diff, CancellationToken token)
        {
            var lines = diff.Lines;
            for (var i = 0; i < lines.Count;)
            {
                token.ThrowIfCancellationRequested();
                var start = i;
                while (i < lines.Count && lines[i].Type == TextDiffLineType.Deleted) i++;
                var split = i;
                while (i < lines.Count && lines[i].Type == TextDiffLineType.Added) i++;
                if (start == i) { i++; continue; }
                if (split - start != i - split) continue;
                for (var n = 0; n < i - split; n++)
                {
                    token.ThrowIfCancellationRequested();
                    var a = lines[start + n];
                    var b = lines[split + n];
                    if (a.Content.Length > 1024 || b.Content.Length > 1024) continue;
                    var changes = TextInlineChange.Compare(a.Content, b.Content);
                    if (changes.Count > 16) continue;
                    foreach (var c in changes)
                    {
                        if (c.DeletedCount > 0) a.Highlights.Add(new(c.DeletedStart, c.DeletedCount));
                        if (c.AddedCount > 0) b.Highlights.Add(new(c.AddedStart, c.AddedCount));
                    }
                }
            }
        }
    }
}
