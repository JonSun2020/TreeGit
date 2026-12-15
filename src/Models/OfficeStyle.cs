using System;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;

namespace SourceGit.Models
{
    internal sealed record OfficeRun(int Start, int Length, OfficeFont Font);
    internal sealed record OfficeFont(bool Bold, bool Italic, bool Underline, bool Strike, string Family,
        double Size, string Color, string Highlight, string Vertical);

    internal sealed record OfficeStyle(string Key, OfficeFont Font, string Fill, string Alignment,
        OfficeRun[] Runs = null, string Number = null, string Edges = "")
    {
        internal static string Property(XElement node, string key, string attr = "val") =>
            Attr(node?.Element(node.Name.Namespace + key), attr);

        private static string Attr(XElement node, string name) =>
            node?.Attributes().FirstOrDefault(a => a.Name.LocalName == name)?.Value;

        internal static OfficeFont ReadFont(XElement font, bool word)
        {
            if (font == null) return null;
            bool Enabled(string key) => font.Element(font.Name.Namespace + key) is { } item &&
                Attr(item, "val") is not ("false" or "off" or "0" or "none");
            var family = word ? Property(font, "rFonts", "eastAsia") ?? Property(font, "rFonts", "ascii") : Property(font, "name");
            if (family?.Length > 100 || family?.IndexOfAny(['/', '\\', '#', ':', ',']) >= 0) family = null;
            double.TryParse(Property(font, "sz"), NumberStyles.Float, CultureInfo.InvariantCulture, out var size);
            return new(Enabled("b"), Enabled("i"), Enabled("u"), Enabled("strike"), family,
                double.IsFinite(size) && size > 0 ? Math.Clamp(size * (word ? 2 : 4) / 3, 6, 96) : 0,
                Property(font, "color", word ? "val" : "rgb"), Property(font, "highlight") ?? Property(font, "shd", "fill"),
                Property(font, "vertAlign"));
        }

        internal string Display(string value)
        {
            if (Number == null || !double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) || !double.IsFinite(n))
                return value;
            var pattern = Number switch
            {
                "@1" => "0", "@2" => "0.00", "@3" => "#,##0", "@4" => "#,##0.00", "@9" => "0%", "@10" => "0.00%",
                "@11" => "0.00E+00", "@14" => "M/d/yy", "@15" => "d-MMM-yy", "@16" => "d-MMM", "@17" => "MMM-yy",
                "@18" => "h:mm tt", "@19" => "h:mm:ss tt", "@20" => "H:mm", "@21" => "H:mm:ss", "@22" => "M/d/yy H:mm",
                "yyyy-mm-dd" => "yyyy-MM-dd", "yyyy-mm-dd h:mm:ss" => "yyyy-MM-dd H:mm:ss",
                _ => Number,
            };
            if (pattern.Length is 0 or > 64 || pattern.StartsWith('@') && int.TryParse(pattern.AsSpan(1), out _)) return value;
            try
            {
                if (pattern.IndexOfAny(['M','H','h','y']) >= 0 && n >= 1 && n < 2958466 &&
                    pattern.All(c => "yMdHhmst-/: .".Contains(c)))
                    return DateTime.FromOADate(n < 60 ? n + 1 : n).ToString(pattern, CultureInfo.InvariantCulture);
                if (pattern.Contains('0') && pattern.All(c => "#0,.%+-E ()$¥€".Contains(c)))
                    return n.ToString(pattern, CultureInfo.InvariantCulture);
            }
            catch (Exception e) when (e is ArgumentException or FormatException) { }
            return value;
        }
    }
}
