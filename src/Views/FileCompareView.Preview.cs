using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SourceGit.Models;
using SourceGit.ViewModels;

namespace SourceGit.Views
{
    public partial class FileCompareView
    {
        private CancellationTokenSource _preview;
        private Avalonia.Media.Imaging.Bitmap _bitmap;

        private void ClearPanes()
        {
            _preview?.Cancel();
            _preview = null;
            LeftPreview.Content = RightPreview.Content = null;
            _bitmap?.Dispose();
            _bitmap = null;
        }

        private static Control Reading(string text) => new TextBlock
        {
            Text = text, Margin = new Thickness(12), TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };

        private static Control Editor(string text, bool lines = true)
        {
            if (text.Length == 0) return Reading(App.Text("Diff.EmptyFile"));
            return new AvaloniaEdit.TextEditor
            {
                IsReadOnly = true, ShowLineNumbers = lines, Text = text,
                FontFamily = Application.Current.FindResource("Fonts.Monospace") as FontFamily ?? FontFamily.Default,
                Padding = new Thickness(6), HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
            };
        }

        private async Task PreviewAsync(ContentControl target, string file, FileCompareMode mode)
        {
            using var cancel = new CancellationTokenSource();
            _preview = cancel;
            var token = cancel.Token;
            try
            {
                var result = await Task.Run(() => LoadSingleAsync(file, mode, token), token);
                if (cancel.IsCancellationRequested)
                {
                    (result.Content as IDisposable)?.Dispose();
                    return;
                }
                if (result.Warning != null) Message(result.Warning);
                switch (result.Content)
                {
                    case Avalonia.Media.Imaging.Bitmap bitmap:
                        _bitmap = bitmap;
                        target.Content = new Image { Source = bitmap, Stretch = Stretch.Uniform, Margin = new Thickness(10) };
                        break;
                    case List<OfficeRow> rows when rows.Count == 0:
                        target.Content = Reading(App.Text("Diff.EmptyFile"));
                        break;
                    case List<OfficeRow> rows:
                        if (Path.GetExtension(file).StartsWith(".xls", StringComparison.OrdinalIgnoreCase))
                        {
                            OfficeSheetGrid grid = null;
                            grid = new OfficeSheetGrid(rows, index => grid.Select(index), single: true);
                            grid.SetRows(rows.Where(r => r.Kind != "Track").ToArray());
                            target.Content = grid;
                        }
                        else
                        {
                            OfficeWordPages pages = null;
                            pages = new OfficeWordPages(index => pages.Select(index), single: true);
                            pages.SetRows(rows.ToArray());
                            target.Content = pages;
                        }
                        break;
                    case string text:
                        target.Content = Editor(text, !result.Hex);
                        break;
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception)
            {
                if (token.IsCancellationRequested) return;
                Message("FileCompare.Unreadable");
                target.Content = Reading(Notice.Text);
            }
            finally
            {
                if (_preview == cancel) _preview = null;
            }
        }

        private static async Task<(object Content, string Warning, bool Hex)> LoadSingleAsync(
            string file, FileCompareMode mode, CancellationToken token)
        {
            string warning = null;
            var decoder = ViewModels.ImageSource.GetDecoder(file);
            if (mode == FileCompareMode.Auto && OfficeComparison.Supports(file))
            {
                try
                {
                    var rows = OfficeComparison.Preview(file, token);
                    return (rows, rows.Any(r => r.MissingThumbnail) ? "Office.ImageWarning" : null, false);
                }
                catch (OfficePreviewException error) { warning = "Office." + error.Reason; }
            }
            else if (mode == FileCompareMode.Auto && decoder != ImageDecoder.None)
            {
                var image = await ViewModels.ImageSource.FromFileAsync(file, decoder, token).ConfigureAwait(false);
                if (image.Bitmap != null) return (image.Bitmap, null, false);
                warning = "FileCompare.BadImage";
            }
            else if (mode != FileCompareMode.Hex)
            {
                var text = await DiffContext.ReadTextAsync(file, mode, 0, token, key => warning = key).ConfigureAwait(false);
                if (text != null) return (text, null, false);
                if (mode == FileCompareMode.Text) warning ??= "FileCompare.NotText";
            }

            token.ThrowIfCancellationRequested();
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var bytes = new byte[Math.Min(65536, stream.Length)];
            stream.ReadExactly(bytes);
            var hex = new StringBuilder();
            if (stream.Length > bytes.Length) hex.AppendLine(App.Text("FileCompare.PreviewLimit", bytes.Length));
            for (var i = 0; i < bytes.Length; i += 16)
            {
                hex.Append(i.ToString("X8")).Append("   ");
                for (var j = i; j < Math.Min(bytes.Length, i + 16); j++)
                    hex.Append(bytes[j].ToString("X2")).Append(' ');
                hex.AppendLine();
            }
            return (hex.ToString(), warning, true);
        }
    }
}
