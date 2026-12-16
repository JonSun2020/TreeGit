using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;

namespace SourceGit.Models
{
    internal sealed record WordPage(double Width = 816, double Height = 1056, double Left = 96, double Right = 96,
        double Top = 96, double Bottom = 96)
    {
        public double TextWidth => Math.Max(1, Width - Left - Right);

        internal static double Twips(XElement node, string name, double fallback = 0) =>
            int.TryParse(node?.Attributes().FirstOrDefault(a => a.Name.LocalName == name)?.Value, out var value)
                ? Math.Clamp(value / 15d, 0, 4000) : fallback;

        internal static WordPage Read(XElement section)
        {
            var w = section.Name.Namespace;
            var size = section.Element(w + "pgSz");
            var margin = section.Element(w + "pgMar");
            return new(Math.Max(96, Twips(size, "w", 816)), Math.Max(96, Twips(size, "h", 1056)),
                Twips(margin, "left", 96), Twips(margin, "right", 96), Twips(margin, "top", 96), Twips(margin, "bottom", 96));
        }
    }

    internal sealed record WordLayout(WordPage Page, double Width = 0, double Height = 0, double Indent = 0,
        double Right = 0, double Leading = 0, bool Break = false, int Table = 0, int Row = 0);

    internal sealed class SheetLayout
    {
        private readonly Dictionary<int, double> _heights = [];
        private readonly Dictionary<int, double> _widths = [];
        private double _defaultHeight = 20, _defaultWidth = 64;
        private int _budget = 100000;

        public IEnumerable<int> SizedRows => _heights.Keys;
        public IEnumerable<int> SizedColumns => _widths.Keys;
        public bool HasHeight(int row) => _heights.ContainsKey(row);
        public bool HasWidth(int column) => _widths.ContainsKey(column);
        public double Width(int column) => _widths.GetValueOrDefault(column, _defaultWidth);
        public double Height(int row) => _heights.GetValueOrDefault(row, _defaultHeight);

        // Excel stores widths in Normal-font digit units and heights in points.
        public void Columns(int first, int last, double characters)
        {
            if (first < 1 || last < first || last > 16384 || (_budget -= last - first + 1) < 0)
                throw new System.IO.InvalidDataException();
            var pixels = Math.Clamp(Math.Round(characters * 7), 1, 2048);
            for (var i = first; i <= last; i++) _widths[i] = pixels;
        }

        public void Row(int index, double pixels)
        {
            if (index <= 0 || index > 1048576 || pixels <= 0) return;
            if (_heights.Count >= 100000) throw new System.IO.InvalidDataException();
            _heights[index] = Math.Clamp(pixels, 1, 546);
        }

        public void Read(System.Xml.XmlReader reader)
        {
            double Number(string name, double fallback) => double.TryParse(reader.GetAttribute(name), NumberStyles.Float,
                CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) && n > 0 ? n : fallback;
            switch (reader.LocalName)
            {
                case "sheetFormatPr":
                    _defaultHeight = Math.Clamp(Number("defaultRowHeight", 15) * 4 / 3, 1, 546);
                    _defaultWidth = Math.Clamp(Math.Round(Number("defaultColWidth", 64d / 7) * 7), 1, 2048);
                    break;
                case "col":
                    Columns((int)Number("min", 0), (int)Number("max", 0), Number("width", _defaultWidth / 7));
                    break;
                case "row":
                    if (reader.GetAttribute("ht") != null) Row((int)Number("r", 0), Number("ht", 0) * 4 / 3);
                    break;
            }
        }
    }
}
