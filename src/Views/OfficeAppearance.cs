using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using SourceGit.Models;

namespace SourceGit.Views
{
    internal static class OfficeAppearance
    {
        public static IBrush Brush(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length > 32 || value == "auto") return null;
            if (value.Length is 6 or 8 && uint.TryParse(value, System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out var rgb))
                return new SolidColorBrush(Color.FromUInt32(rgb | 0xff000000));
            return Color.TryParse(value, out var color) ? new SolidColorBrush(color) : null;
        }

        public static TextAlignment Align(OfficeStyle style, TextAlignment fallback) => style?.Alignment switch
        {
            "left" or "start" => TextAlignment.Left,
            "right" or "end" => TextAlignment.Right,
            "center" or "centerContinuous" => TextAlignment.Center,
            "both" or "justify" => TextAlignment.Justify,
            _ => fallback,
        };

        public static Typeface Face(OfficeFont font) => new(
            string.IsNullOrWhiteSpace(font?.Family) ? FontFamily.Default : new FontFamily(font.Family),
            font?.Italic == true ? FontStyle.Italic : FontStyle.Normal,
            font?.Bold == true ? FontWeight.Bold : FontWeight.Normal);

        public static TextDecorationCollection Decorations(OfficeFont font)
        {
            if (font is not { Underline: true } && font is not { Strike: true }) return null;
            if (font.Underline && font.Strike) return [TextDecorations.Underline[0], TextDecorations.Strikethrough[0]];
            return font.Underline ? TextDecorations.Underline : TextDecorations.Strikethrough;
        }

        public static void Render(TextBlock block, string value, OfficeStyle style)
        {
            block.TextAlignment = Align(style, TextAlignment.Left);
            block.Background = Brush(style?.Fill) ?? Brushes.White;
            block.Foreground = Brushes.Black;
            var offset = 0;
            if (style?.Runs != null)
            {
                foreach (var run in style.Runs)
                {
                    if (run.Start < offset || run.Start + run.Length > value.Length) continue;
                    if (offset < run.Start) Add(value[offset..run.Start], null);
                    offset = run.Start + run.Length;
                    Add(value[run.Start..offset], run.Font);
                }
            }
            if (offset < value.Length) Add(value[offset..], style?.Font);
            if (value.Length == 0) block.MinHeight = 18;

            void Add(string text, OfficeFont font)
            {
                var inline = new Run(text);
                if (font != null)
                {
                    var face = Face(font);
                    inline.FontFamily = face.FontFamily;
                    inline.FontWeight = face.Weight;
                    inline.FontStyle = face.Style;
                    if (font.Size > 0) inline.FontSize = font.Size;
                    if (Brush(font.Color) is { } ink) inline.Foreground = ink;
                    if (Brush(font.Highlight) is { } fill) inline.Background = fill;
                    if (Decorations(font) is { } lines) inline.TextDecorations = lines;
                    if (font.Vertical == "superscript") inline.BaselineAlignment = BaselineAlignment.Superscript;
                    if (font.Vertical == "subscript") inline.BaselineAlignment = BaselineAlignment.Subscript;
                }
                block.Inlines.Add(inline);
            }
        }
    }
}
