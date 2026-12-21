using System;
using System.Collections.Generic;

using Avalonia;
using Avalonia.Interactivity;
using Avalonia.Media;

using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using AvaloniaEdit.TextMate;

namespace SourceGit.Views
{
    public class CommandLogContentPresenter : TextEditor, Models.ICommandLogReceiver
    {
        public class LineStyleTransformer : DocumentColorizingTransformer
        {
            protected override void ColorizeLine(DocumentLine line)
            {
                var content = CurrentContext.Document.GetText(line);
                if (content.StartsWith("$ git ", StringComparison.Ordinal))
                {
                    ChangeLinePart(line.Offset, line.Offset + 1, v =>
                    {
                        v.TextRunProperties.SetForegroundBrush(Brushes.Orange);
                    });

                    ChangeLinePart(line.Offset + 2, line.EndOffset, v =>
                    {
                        var old = v.TextRunProperties.Typeface;
                        v.TextRunProperties.SetTypeface(new Typeface(old.FontFamily, old.Style, FontWeight.Bold));
                    });
                }
                else if (content.StartsWith("remote: ", StringComparison.Ordinal))
                {
                    ChangeLinePart(line.Offset, line.Offset + 7, v =>
                    {
                        v.TextRunProperties.SetForegroundBrush(Brushes.SeaGreen);
                    });
                }
                else
                {
                    foreach (var err in _errors)
                    {
                        var idx = content.IndexOf(err, StringComparison.Ordinal);
                        if (idx >= 0)
                        {
                            ChangeLinePart(line.Offset + idx, line.Offset + idx + err.Length, v =>
                            {
                                var old = v.TextRunProperties.Typeface;
                                v.TextRunProperties.SetForegroundBrush(Brushes.Red);
                                v.TextRunProperties.SetTypeface(new Typeface(old.FontFamily, old.Style, FontWeight.Bold));
                            });
                        }
                    }
                }
            }

            private readonly List<string> _errors = ["! [rejected]", "! [remote rejected]"];
        }

        public static readonly DirectProperty<CommandLogContentPresenter, object> LogProperty =
            AvaloniaProperty.RegisterDirect<CommandLogContentPresenter, object>(
                nameof(Log),
                static o => o.Log,
                static (o, v) => o.Log = v);

        public object Log
        {
            get => _log;
            set => SetAndRaise(LogProperty, ref _log, value);
        }

        protected override Type StyleKeyOverride => typeof(TextEditor);

        public CommandLogContentPresenter() : base(new TextArea(), new TextDocument())
        {
            IsReadOnly = true;
            ShowLineNumbers = false;
            WordWrap = false;

            TextArea.TextView.Margin = new Thickness(4, 0);
            TextArea.TextView.Options.EnableHyperlinks = false;
            TextArea.TextView.Options.EnableEmailHyperlinks = false;
            TextArea.TextView.Options.AllowScrollBelowDocument = false;
        }

        public void OnReceiveCommandLog(string line)
        {
            // Compact in batches so a long command does not grow the editor forever.
            if (Log is ViewModels.CommandLog log && line.Length + (long)Document.TextLength > 2 * ViewModels.CommandLog.MaximumLength)
                ReplaceContent(log.Content);
            else
                AppendText(line + Environment.NewLine);
            ScrollToEnd();
        }

        protected override void OnLoaded(RoutedEventArgs e)
        {
            base.OnLoaded(e);

            if (_textMate == null)
            {
                if (Log is ViewModels.CommandLog log)
                    ShowLog(log);
                _textMate = Models.TextMateHelper.CreateForEditor(this);
                Models.TextMateHelper.SetGrammarByFileName(_textMate, "Log.log");
                TextArea.TextView.LineTransformers.Add(_lineStyle);
            }
        }

        protected override void OnUnloaded(RoutedEventArgs e)
        {
            base.OnUnloaded(e);

            if (Log is ViewModels.CommandLog log)
                log.Unsubscribe(this);
            TextArea.TextView.LineTransformers.Remove(_lineStyle);
            _textMate?.Dispose();
            _textMate = null;
            var transformers = TextArea.TextView.LineTransformers;
            for (var i = transformers.Count - 1; i >= 0; i--)
                if (transformers[i] is TextMateColoringTransformer)
                    transformers.RemoveAt(i);
        }

        private void ReplaceContent(string content)
        {
            // A background tokenizer may still be reading the previous document.
            Document = new TextDocument(content);
            Document.UndoStack.SizeLimit = 0;
            CaretOffset = 0;
        }

        private void ShowLog(ViewModels.CommandLog log)
        {
            ReplaceContent(log.Content);
            if (!log.IsComplete)
                log.Subscribe(this);
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);

            if (change.Property == LogProperty)
            {
                if (change.OldValue is ViewModels.CommandLog oldLog)
                    oldLog.Unsubscribe(this);

                if (change.NewValue is ViewModels.CommandLog newLog)
                {
                    if (_textMate != null)
                        ShowLog(newLog);
                }
                else
                {
                    ReplaceContent(change.NewValue as string ?? string.Empty);
                }
            }
            else if (change.Property.Name == nameof(ActualThemeVariant) && change.NewValue != null)
            {
                Models.TextMateHelper.SetThemeByApp(_textMate);
            }
        }

        private readonly LineStyleTransformer _lineStyle = new();
        private object _log = null;
        private TextMate.Installation _textMate = null;
    }
}
