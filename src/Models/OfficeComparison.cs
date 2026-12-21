using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Xml;
using System.Xml.Linq;

namespace SourceGit.Models
{
    // Null denotes an absent block. Empty strings are real, present content.
    internal sealed record OfficeRow(string Group, string Location, string Before, string After)
    {
        public int Line { get; init; }
        public string OldCellValue { get; init; }
        public string NewCellValue { get; init; }
        public int Column { get; init; }
        public int OldRow { get; init; }
        public int NewRow { get; init; }
        public int OldColumn { get; init; }
        public int NewColumn { get; init; }
        public string Kind { get; init; } = "Content";
        public SheetImage OldPicture { get; init; }
        public SheetImage NewPicture { get; init; }
        public byte[] OldImage { get; init; }
        public byte[] NewImage { get; init; }
        public WordLayout OldLayout { get; init; }
        public WordLayout NewLayout { get; init; }
        public double OldWidth { get; init; }
        public double NewWidth { get; init; }
        public double OldHeight { get; init; }
        public double NewHeight { get; init; }
        public OfficeStyle OldStyle { get; init; }
        public OfficeStyle NewStyle { get; init; }
        public bool MissingThumbnail => Kind == "Picture" &&
            (Before != null && OldImage == null || After != null && NewImage == null);
        public bool IsHeight => Kind is "RowHeight" or "DefaultHeight";
        public bool IsWidth => Kind is "ColumnWidth" or "DefaultWidth";
        public bool Changed => Kind == "Format" || Before != After || OldPicture?.Digest != NewPicture?.Digest;
    }

    internal sealed class OfficePreviewException(bool old, string reason, Exception inner = null) : Exception(reason, inner)
    {
        public bool Old { get; } = old;
        public string Reason { get; } = reason;
    }

    internal static partial class OfficeComparison
    {
        private const int MaxEntries = 100000;
        private readonly record struct Block(string Location, string Text, OfficeStyle Style, Picture[] Pictures, string Comment = null, string Revision = null, string Objects = null, WordLayout Layout = null);
        private readonly record struct Cell(string Type, string Value, string Formula, OfficeStyle Style, string Comment = null);
        private sealed class Sheet : SortedDictionary<(int Row, int Column), Cell>
        {
            public string Objects { get; set; }
            public List<SheetImage> Pictures { get; } = [];
            public SheetLayout Layout { get; } = new();
        }

        public static bool Supports(string path) => Path.GetExtension(path).ToLowerInvariant() is ".docx" or ".xlsx" or ".doc" or ".xls";

        // Parse only the populated side. Mirror its values for neutral (unchanged) rendering.
        internal static List<OfficeRow> Preview(string path, CancellationToken token)
        {
            using var file = new BinaryComparison(path, path, shareForLocalPreview: true) { NewExists = false };
            var rows = Compare(file, path, token);
            for (var i = 0; i < rows.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var row = rows[i];
                rows[i] = row with
                {
                    Kind = row.Kind == "Format" ? "Content" : row.Kind,
                    After = row.Before, NewPicture = row.OldPicture, NewImage = row.OldImage, NewLayout = row.OldLayout, NewStyle = row.OldStyle,
                    NewCellValue = row.OldCellValue, NewColumn = row.OldColumn, NewRow = row.OldRow,
                    NewHeight = row.OldHeight, NewWidth = row.OldWidth,
                };
            }
            return rows;
        }

        public static List<OfficeRow> Compare(BinaryComparison snapshot, string path, CancellationToken token, string oldPath = null)
        {
            var rows = new List<OfficeRow>();
            if (Path.GetExtension(path).ToLowerInvariant() is ".docx" or ".doc")
            {
                var a = Read(true, p => p.Word(), p => p.Word());
                var b = Read(false, p => p.Word(), p => p.Word());
                var pairs = MergeConflictComparison.AlignLines(Keys(a), Keys(b));
                var line = 0;
                (WordPage Left, WordPage Right) lastPages = default;
                foreach (var (i, j) in pairs)
                {
                    token.ThrowIfCancellationRequested();
                    var left = i < 0 ? default : a[i];
                    var right = j < 0 ? default : b[j];
                    var location = i >= 0 && j >= 0 && left.Location != right.Location
                        ? $"{left.Location} → {right.Location}" : left.Location ?? right.Location;
                    line++;
                    var styled = i >= 0 && j >= 0 && left.Style?.Key != right.Style?.Key;
                    if (left.Layout is { } oldLayout && right.Layout is { } newLayout)
                    {
                        var pages = (oldLayout.Page, newLayout.Page);
                        styled |= pages != lastPages && oldLayout.Page != newLayout.Page ||
                            oldLayout with { Page = newLayout.Page, Table = 0, Row = 0 } != newLayout with { Table = 0, Row = 0 };
                        lastPages = pages;
                    }
                    if (styled || left.Text?.Length > 0 || right.Text?.Length > 0 || left.Pictures == null && right.Pictures == null)
                        rows.Add(new("", location, left.Text, right.Text)
                        {
                            Line = line, Kind = styled ? "Format" : "Content",
                            OldStyle = left.Style, NewStyle = right.Style,
                            OldLayout = left.Layout, NewLayout = right.Layout,
                        });
                    var detailStart = rows.Count;
                    ComparePictures(rows, location, line, left.Pictures, right.Pictures);
                    Detail("Comment", left.Comment, right.Comment);
                    Detail("Revision", left.Revision, right.Revision);
                    Detail("Object", left.Objects, right.Objects);
                    for (var n = detailStart; n < rows.Count; n++)
                        rows[n] = rows[n] with { OldLayout = left.Layout, NewLayout = right.Layout };

                    void Detail(string kind, string before, string after)
                    {
                        if (before != null || after != null)
                            rows.Add(new("", location, before, after) { Line = line, Kind = kind });
                    }
                }
                return rows;

                static string[] Keys(List<Block> blocks) =>
                    blocks.Select(b => b.Location[0] + b.Text).ToArray();
            }

            var oldBook = Read(true, p => p.Excel(), p => p.Excel());
            var newBook = Read(false, p => p.Excel(), p => p.Excel());
            foreach (var name in oldBook.Keys.Union(newBook.Keys))
            {
                oldBook.TryGetValue(name, out var a);
                newBook.TryGetValue(name, out var b);
                if (a == null || b == null)
                    rows.Add(new(name, "▦", a == null ? null : name, b == null ? null : name));
                a ??= new();
                b ??= new();
                if (a.Objects != null || b.Objects != null)
                    rows.Add(new(name, "▦", a.Objects, b.Objects) { Kind = "Object" });
                CompareSheet(rows, name, a, b, token);
            }
            return rows;

            T Read<T>(bool old, Func<Package, T> parse, Func<LegacyOffice, T> legacy) where T : new()
            {
                token.ThrowIfCancellationRequested();
                if (!(old ? snapshot.OldExists : snapshot.NewExists)) return new T();
                var size = old ? snapshot.OldSize : snapshot.NewSize;
                if (size == 0) throw new OfficePreviewException(old, "Empty");
                if (size > 32 * 1024 * 1024) throw new OfficePreviewException(old, "FileLimit");
                try
                {
                    using var input = snapshot.OpenRead(old, token);
                    Span<byte> header = stackalloc byte[8];
                    input.ReadExactly(header);
                    input.Position = 0;
                    ReadOnlySpan<byte> compound = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];
                    if (header.SequenceEqual(compound))
                    {
                        var bytes = snapshot.Read(old, 0, (int)size);
                        // A compound container alone may be an old .doc/.xls with the wrong extension.
                        bool HasStream(string name) => bytes.AsSpan().IndexOf(System.Text.Encoding.Unicode.GetBytes(name + "\0")) >= 0;
                        if (HasStream("EncryptionInfo") && HasStream("EncryptedPackage"))
                            throw new OfficePreviewException(old, "Encrypted");
                        if (Path.GetExtension(old ? oldPath ?? path : path).ToLowerInvariant() is ".doc" or ".xls")
                            return legacy(new LegacyOffice(bytes, old, token));
                        throw new OfficePreviewException(old, "Compound");
                    }
                    using var buffered = new BufferedStream(input, 16384);
                    using var package = new Package(buffered, old, token);
                    return parse(package);
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or XmlException or FormatException
                    or OverflowException or IndexOutOfRangeException or ArgumentException or KeyNotFoundException or InvalidOperationException)
                {
                    throw new OfficePreviewException(old, "Invalid", ex);
                }
            }
        }

        internal static string Address((int Row, int Column) cell) => ColumnName(cell.Column) + cell.Row;

        private static string ColumnName(int column)
        {
            var letters = "";
            for (var n = column; n > 0; n /= 26)
                letters = (char)('A' + --n % 26) + letters;
            return letters;
        }

        private static (int, int) ParseAddress(string address)
        {
            var col = 0;
            var i = 0;
            while (i < address.Length && address[i] is >= 'A' and <= 'Z')
            {
                col = col * 26 + address[i++] - 'A' + 1;
                if (col > 16384) throw new InvalidDataException();
            }
            if (col == 0 || !int.TryParse(address.AsSpan(i), out var row) || row is < 1 or > 1048576)
                throw new InvalidDataException();
            return (row, col);
        }

        private sealed partial class Package(Stream data, bool old, CancellationToken token) : IDisposable
        {
            private readonly ZipArchive _zip = new(data, ZipArchiveMode.Read, leaveOpen: true);
            private long _remaining = 24 * 1024 * 1024;
            private int _items = MaxEntries;
            private long _textRemaining = 12 * 1024 * 1024;

            public void Dispose() => _zip.Dispose();

            // Read only the named XML parts. Never unpack paths, fetch links or evaluate formulas.
            private IEnumerable<XElement> Elements(string path, string tag, bool optional = false, SheetLayout layout = null)
            {
                var part = _zip.GetEntry(path);
                if (optional && part == null) yield break;
                if (part == null) throw new InvalidDataException();
                if (part.IsEncrypted) throw new OfficePreviewException(old, "Encrypted");
                if ((_remaining -= part.Length) < 0) throw new OfficePreviewException(old, "XmlLimit");
                using var stream = part.Open();
                using var reader = XmlReader.Create(stream, new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null,
                    MaxCharactersInDocument = Math.Max(1, part.Length),
                });
                var root = tag switch
                {
                    "p" => "document",
                    "comment" or "author" => "comments",
                    "threadedComment" => "ThreadedComments",
                    "person" => "personList",
                    "Relationship" => "Relationships",
                    "si" => "sst",
                    "sheet" => "workbook",
                    "styles" => "styleSheet",
                    "style" => "styles",
                    "c" => "worksheet",
                    "wsDr" or "metadata" or "rvData" or "rvStructures" or "richValueRels" or "cellImages" => tag,
                    _ => throw new InvalidDataException(),
                };
                if (reader.MoveToContent() != XmlNodeType.Element || reader.LocalName != root)
                    throw new InvalidDataException();
                var ns = reader.NamespaceURI;
                if (tag == "styles" || tag == root)
                {
                    yield return XElement.Load(reader, LoadOptions.PreserveWhitespace);
                    yield break;
                }
                var bodySeen = false;
                while (reader.Read())
                {
                    token.ThrowIfCancellationRequested();
                    if (reader.NodeType != XmlNodeType.Element || reader.NamespaceURI != ns) continue;
                    layout?.Read(reader);
                    if (tag == "p")
                    {
                        if (reader.LocalName == "body") bodySeen = true;
                        if (!bodySeen || reader.LocalName is not ("p" or "tbl" or "sectPr")) continue;
                    }
                    else if (reader.LocalName != tag) continue;
                    if (--_items < 0) throw new OfficePreviewException(old, "CountLimit");
                    using var subtree = reader.ReadSubtree();
                    yield return XElement.Load(subtree, LoadOptions.PreserveWhitespace);
                }
                if (tag == "p" && !bodySeen) throw new InvalidDataException();
            }

            public List<Block> Word()
            {
                var targets = Elements("word/_rels/document.xml.rels", "Relationship", true)
                    .Where(e => (string)e.Attribute("TargetMode") != "External" &&
                        ((string)e.Attribute("Type"))?.EndsWith("/image", StringComparison.Ordinal) == true)
                    .ToDictionary(e => (string)e.Attribute("Id"), e => (string)e.Attribute("Target"));
                var comments = Elements("word/comments.xml", "comment", true).ToDictionary(
                    e => Attribute(e, "id"), e => Attribute(e, "author") + " · " + PlainText(e));
                var styles = Elements("word/styles.xml", "style", true)
                    .Where(e => Attribute(e, "styleId").Length > 0)
                    .ToDictionary(e => Attribute(e, "styleId"));
                var result = new List<Block>();
                var paragraph = 0;
                var table = 0;
                var sectionStart = 0;
                var defaultPage = new WordPage();
                void FinishSection(XElement section)
                {
                    var page = WordPage.Read(section);
                    for (; sectionStart < result.Count; sectionStart++)
                    {
                        var block = result[sectionStart];
                        result[sectionStart] = block with { Layout = block.Layout with
                        {
                            Page = page, Break = block.Layout.Break || sectionStart > 0 && result[sectionStart - 1].Layout.Page != page,
                        }};
                    }
                }
                foreach (var element in Elements("word/document.xml", "p"))
                {
                    var w = element.Name.Namespace;
                    if (element.Name == w + "sectPr") FinishSection(element);
                    else if (element.Name == w + "p")
                    {
                        var props = element.Element(w + "pPr");
                        var ind = props?.Element(w + "ind");
                        var spacing = props?.Element(w + "spacing");
                        var leading = WordPage.Twips(spacing, "line");
                        if (spacing != null && Attribute(spacing, "lineRule") is "" or "auto") leading *= 1.15;
                        var pageBreak = props?.Element(w + "pageBreakBefore") != null ||
                            element.Descendants(w + "br").Any(e => Attribute(e, "type") == "page");
                        Add($"¶{++paragraph}", Text(element), element, new(defaultPage,
                            Indent: WordPage.Twips(ind, "left"), Right: WordPage.Twips(ind, "right"), Leading: leading, Break: pageBreak));
                        if (props?.Element(w + "sectPr") is { } end) FinishSection(end);
                    }
                    else
                    {
                        table++;
                        var grid = element.Element(w + "tblGrid")?.Elements(w + "gridCol")
                            .Select(c => WordPage.Twips(c, "w")).ToArray() ?? [];
                        var row = 0;
                        foreach (var tr in element.Elements(w + "tr"))
                        {
                            row++;
                            var col = 0;
                            var x = 0d;
                            var height = WordPage.Twips(tr.Element(w + "trPr")?.Element(w + "trHeight"), "val");
                            foreach (var cell in tr.Elements(w + "tc"))
                            {
                                token.ThrowIfCancellationRequested();
                                if (--_items < 0) throw new OfficePreviewException(old, "CountLimit");
                                var props = cell.Element(w + "tcPr");
                                var size = props?.Element(w + "tcW");
                                var width = size != null && Attribute(size, "type") == "dxa" ? WordPage.Twips(size, "w") : 0;
                                var span = int.TryParse(OfficeStyle.Property(props, "gridSpan"), out var count) ? Math.Clamp(count, 1, 16384) : 1;
                                if (width == 0 && col < grid.Length)
                                    for (var k = col; k < Math.Min(grid.Length, col + span); k++) width += grid[k];
                                if (width <= 0) width = 96;
                                Add($"T{table} · R{row}C{col + 1}", string.Join("\n", cell.Descendants(w + "p").Select(Text)), cell,
                                    new(defaultPage, width, height, x, Table: table, Row: row));
                                x += width;
                                col += span;
                            }
                        }
                    }

                    string Text(XElement p) => string.Concat(p.Descendants()
                        .Where(e => e.Name.Namespace == w && e.Ancestors(w + "p").FirstOrDefault() == p)
                        .Select(e => e.Name.LocalName switch
                        {
                            "t" => e.Value,
                            "tab" => "\t",
                            "br" or "cr" => "\n",
                            _ => "",
                        }));
                    void Add(string location, string value, XElement source, WordLayout layout)
                    {
                        if (value.Length > 65536) throw new OfficePreviewException(old, "TextLimit");
                        var notes = source.Descendants(w + "commentReference")
                            .Select(e => comments.GetValueOrDefault(Attribute(e, "id"))).Where(t => t != null);
                        var revisions = source.Descendants().Where(e => e.Name.Namespace == w &&
                            e.Name.LocalName is "ins" or "del" or "moveFrom" or "moveTo" or "rPrChange" or "pPrChange")
                            .Select(e => $"{RevisionMark(e.Name.LocalName)} {Attribute(e, "author")} {Attribute(e, "date")} · {PlainText(e)}");
                        result.Add(new(location, value, WordStyle(source, styles), Pictures(source, targets),
                            Join(notes), Join(revisions), WordObjects(source), layout));
                    }
                }
                return result;
            }

            public Dictionary<string, Sheet> Excel()
            {
                var book = new Dictionary<string, Sheet>();
                var targets = Elements("xl/_rels/workbook.xml.rels", "Relationship")
                    .Where(e => (string)e.Attribute("TargetMode") != "External")
                    .ToDictionary(e => Required(e, "Id"), e => Required(e, "Target"));
                var styles = ExcelStyles(Elements("xl/styles.xml", "styles", true).SingleOrDefault());
                var strings = Elements("xl/sharedStrings.xml", "si", true).Select(RichText).ToList();
                foreach (var sheet in Elements("xl/workbook.xml", "sheet"))
                {
                    var id = sheet.Attributes().First(a => a.Name.LocalName == "id").Value;
                    var target = targets[id];
                    var part = target.StartsWith('/') ? target[1..] : "xl/" + target;
                    if (!part.StartsWith("xl/worksheets/", StringComparison.Ordinal)) throw new OfficePreviewException(old, "Sheet");
                    var cells = new Sheet();
                    book.Add(Required(sheet, "name"), cells);
                    foreach (var c in Elements(part, "c", layout: cells.Layout))
                    {
                        var ns = c.Name.Namespace;
                        var type = (string)c.Attribute("t") ?? "n";
                        var value = c.Element(ns + "v")?.Value;
                        var formula = c.Element(ns + "f");
                        var expression = formula?.Value;
                        if (formula?.Attribute("si") is { } shared)
                            expression += $" [shared {shared.Value}]";
                        if (type == "s")
                        {
                            value = strings[int.Parse(value)];
                            type = "str";
                        }
                        else if (type == "inlineStr")
                        {
                            value = RichText(c);
                            type = "str";
                        }
                        var address = ParseAddress(Required(c, "r"));
                        if (TryCellImage(cells, address, c, expression))
                        {
                            // Cached #VALUE! and DISPIMG are compatibility data for the same picture.
                            value = expression = null;
                        }
                        var styleIndex = (int?)c.Attribute("s") ?? 0;
                        var style = styleIndex == 0 && styles.Length == 0 ? null : styles[styleIndex];
                        // Excel may serialize otherwise empty default cells after a row resize.
                        if (value == null && expression == null && (style == null || styleIndex == 0 || style.Key == styles[0]?.Key)) continue;
                        if (value?.Length > 65536 || expression?.Length > 65536) throw new OfficePreviewException(old, "TextLimit");
                        // Repeated shared strings can expand far beyond the XML size.
                        _textRemaining -= (value?.Length ?? 0) + (expression?.Length ?? 0);
                        if (_textRemaining < 0) throw new OfficePreviewException(old, "ExpandedLimit");
                        cells.Add(address, new(type, value, expression, style));
                    }
                    ReadSheetDetails(part, cells);
                }
                if (book.Count == 0) throw new InvalidDataException();
                return book;

                static string Required(XElement element, string name) =>
                    (string)element.Attribute(name) ?? throw new InvalidDataException();
                static string RichText(XElement element) => string.Concat(element.Descendants(element.Name.Namespace + "t")
                    .Where(t => t.Parent?.Name.LocalName != "rPh").Select(t => t.Value));
            }
        }
    }
}
