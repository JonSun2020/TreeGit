using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace SourceGit.Models
{
    internal static partial class OfficeComparison
    {
        // Read the root streams only. CFB chain traversal is bounded by the source
        // length and rejects cycles, truncated sectors and invalid stream sizes.
        private sealed class LegacyOffice
        {
            private readonly bool _old;
            private readonly CancellationToken _token;
            private readonly byte[] _file;
            private readonly int _sector;
            private readonly List<int> _fat = [];
            private readonly Dictionary<string, (int Start, int Length)> _streams = new(StringComparer.OrdinalIgnoreCase);

            private static int Int(byte[] data, int offset) => BitConverter.ToInt32(data, offset);
            private static int Short(byte[] data, int offset) => BitConverter.ToUInt16(data, offset);
            private OfficePreviewException Unsupported() => new(_old, "LegacyUnsupported");

            public LegacyOffice(byte[] file, bool old, CancellationToken token)
            {
                _file = file;
                _old = old;
                _token = token;
                var shift = Short(file, 30);
                if (shift is not (9 or 12) || Short(file, 32) != 6 || Int(file, 56) != 4096) throw Unsupported();
                _sector = 1 << shift;
                var count = Int(file, 44);
                if (count < 1 || count > file.Length / _sector) throw new InvalidDataException();
                var fatIds = new HashSet<int>();
                var difat = Int(file, 68);
                var position = 76;
                var end = 512;
                for (var n = 0; n < count; n++)
                {
                    token.ThrowIfCancellationRequested();
                    if (position == end)
                    {
                        position = Offset(difat);
                        end = position + _sector - 4;
                        difat = Int(file, end);
                    }
                    var id = Int(file, position);
                    if (!fatIds.Add(id)) throw new InvalidDataException();
                    var start = Offset(id);
                    for (var p = 0; p < _sector; p += 4) _fat.Add(Int(file, start + p));
                    position += 4;
                }
                var dir = Chain(Int(file, 48), -1);
                if (dir.Length < 128 || dir[66] != 5) throw new InvalidDataException();
                _streams.Add("", Entry(0));
                var pending = new Stack<int>();
                var seen = new HashSet<int>();
                pending.Push(Int(dir, 76));
                while (pending.TryPop(out var id))
                {
                    if (id == -1) continue;
                    if (id <= 0 || id >= dir.Length / 128 || !seen.Add(id)) throw new InvalidDataException();
                    var p = id * 128;
                    pending.Push(Int(dir, p + 68));
                    pending.Push(Int(dir, p + 72));
                    if (dir[p + 66] != 2) continue;
                    var bytes = Short(dir, p + 64);
                    if (bytes < 2 || bytes > 64 || bytes % 2 != 0) throw new InvalidDataException();
                    _streams.Add(Encoding.Unicode.GetString(dir, p, bytes - 2), Entry(p));
                }

                (int, int) Entry(int p)
                {
                    var length = Int(dir, p + 120);
                    if (length < 0 || length > _file.Length) throw new InvalidDataException();
                    return (Int(dir, p + 116), length);
                }
            }

            private int Offset(int id)
            {
                if (id < 0 || id >= _file.Length / _sector - 1) throw new InvalidDataException();
                return (id + 1) * _sector;
            }

            private byte[] Chain(int id, int length, byte[] mini = null, byte[] miniFat = null)
            {
                using var result = new MemoryStream();
                var seen = new HashSet<int>();
                var size = mini == null ? _sector : 64;
                while (id != -2 && (length < 0 || result.Length < length))
                {
                    _token.ThrowIfCancellationRequested();
                    if (!seen.Add(id) || id < 0) throw new InvalidDataException();
                    var offset = mini == null ? Offset(id) : checked(id * size);
                    result.Write(mini ?? _file, offset, length < 0 ? size : Math.Min(size, length - (int)result.Length));
                    id = mini == null ? _fat[id] : Int(miniFat, checked(id * 4));
                }
                if (length >= 0 && result.Length != length) throw new InvalidDataException();
                return result.ToArray();
            }

            private byte[] Stream(string name)
            {
                if (!_streams.TryGetValue(name, out var entry)) throw Unsupported();
                if (entry.Length >= 4096) return Chain(entry.Start, entry.Length);
                var root = _streams[""];
                return Chain(entry.Start, entry.Length, Chain(root.Start, root.Length), Chain(Int(_file, 60), -1));
            }

            // MS-DOC §2.4.1. Map main-story CPs through the CLX piece table.
            public List<Block> Word()
            {
                var data = Stream("WordDocument");
                if (Short(data, 0) != 0xA5EC || Short(data, 2) < 0xC1) throw Unsupported();
                var flags = Short(data, 10);
                if ((flags & 0x8100) != 0) throw new OfficePreviewException(_old, "Encrypted");
                var table = Stream((flags & 512) == 0 ? "0Table" : "1Table");
                var count = Int(data, 76);
                if (count < 0 || count > 12000000) throw Unsupported();
                var p = Int(data, 418);
                var end = checked(p + Int(data, 422));
                if (end > table.Length) throw new InvalidDataException();
                while (p < end && table[p] == 1) p += 3 + Short(table, p + 1);
                if (p >= end || table[p++] != 2) throw Unsupported();
                var length = Int(table, p);
                p += 4;
                if (length < 4 || length > end - p || (length - 4) % 12 != 0) throw new InvalidDataException();
                var pieces = (length - 4) / 12;
                var text = new StringBuilder();
                for (var i = 0; i < pieces && text.Length < count; i++)
                {
                    _token.ThrowIfCancellationRequested();
                    var start = Int(table, p + 4 * i);
                    var next = Math.Min(count, Int(table, p + 4 * i + 4));
                    if (start != text.Length || next < start) throw new InvalidDataException();
                    var fc = Int(table, p + (pieces + 1) * 4 + 8 * i + 2);
                    var compressed = (fc & 0x40000000) != 0;
                    var offset = (fc & 0x3fffffff) / (compressed ? 2 : 1);
                    var encoding = compressed ? CodePagesEncodingProvider.Instance.GetEncoding(1252) : Encoding.Unicode;
                    text.Append(encoding.GetString(data, offset, (next - start) * (compressed ? 1 : 2)));
                }
                if (text.Length != count) throw new InvalidDataException();
                var result = new List<Block>();
                var value = text.ToString().TrimEnd('\r').Replace('\a', '\t').Replace('\v', '\n');
                foreach (var paragraph in value.AsSpan().Split('\r'))
                {
                    if (result.Count >= MaxEntries) throw new OfficePreviewException(_old, "CountLimit");
                    if (paragraph.GetOffsetAndLength(value.Length).Length > 65536) throw new OfficePreviewException(_old, "TextLimit");
                    result.Add(new("¶" + (result.Count + 1), value[paragraph], null, null));
                }
                return result;
            }

            // BIFF8: worksheet offsets are absolute within Workbook. Formula
            // results are saved values, never evaluated. Tokens are compared by digest.
            public Dictionary<string, Sheet> Excel()
            {
                var data = Stream("Workbook");
                if (Short(data, 0) != 0x809 || Short(data, 4) != 0x600) throw Unsupported();
                var sheets = new Dictionary<string, int>();
                var strings = new List<string>();
                var p = 0;
                var remaining = MaxEntries;
                var records = 500000;
                var budget = 12582912;
                while (Next(out var type, out var start, out var end))
                {
                    if (type == 0x2F) throw new OfficePreviewException(_old, "Encrypted");
                    if (type == 0x85)
                    {
                        if (data[start + 5] != 0) throw Unsupported();
                        var wide = (data[start + 7] & 1) != 0;
                        var name = (wide ? Encoding.Unicode : Encoding.Latin1).GetString(data, start + 8,
                            data[start + 6] * (wide ? 2 : 1));
                        sheets.Add(name, Int(data, start));
                    }
                    if (type == 0xFC)
                    {
                        var unique = Int(data, start + 4);
                        if (unique < 0 || unique > MaxEntries) throw new OfficePreviewException(_old, "CountLimit");
                        var cursor = start + 8;
                        for (var i = 0; i < unique; i++)
                        {
                            if (cursor == end) Continue();
                            var length = Short(data, cursor);
                            var flags = data[cursor + 2];
                            cursor += 3;
                            var runs = (flags & 8) == 0 ? 0 : Short(data, cursor);
                            if ((flags & 8) != 0) cursor += 2;
                            var extension = (flags & 4) == 0 ? 0 : Int(data, cursor);
                            if ((flags & 4) != 0) cursor += 4;
                            var value = new StringBuilder();
                            while (length > 0)
                            {
                                if (cursor == end) { Continue(); flags = data[cursor++]; }
                                var wide = (flags & 1) != 0;
                                var take = Math.Min(length, (end - cursor) / (wide ? 2 : 1));
                                if (take < 1) throw Unsupported();
                                var bytes = take * (wide ? 2 : 1);
                                value.Append((wide ? Encoding.Unicode : Encoding.Latin1).GetString(data, cursor, bytes));
                                cursor += bytes;
                                length -= take;
                            }
                            strings.Add(value.ToString());
                            if (extension < 0) throw new InvalidDataException();
                            cursor = checked(cursor + runs * 4 + extension);
                            if (cursor > end) throw Unsupported();
                        }

                        void Continue()
                        {
                            if (!Next(out var continuation, out cursor, out end) || continuation != 0x3C) throw Unsupported();
                        }
                    }
                }
                if (sheets.Count == 0) throw Unsupported();
                var result = new Dictionary<string, Sheet>();
                foreach (var (name, offset) in sheets)
                {
                    var sheet = new Sheet();
                    result.Add(name, sheet);
                    p = offset;
                    if (Short(data, p) != 0x809) throw new InvalidDataException();
                    while (Next(out var type, out var start, out var end))
                    {
                        if (type == 0x7D && end - start >= 6)
                            sheet.Layout.Columns(Short(data, start) + 1, Short(data, start + 2) + 1, Short(data, start + 4) / 256d);
                        if (type == 0x208 && end - start >= 8)
                            sheet.Layout.Row(Short(data, start) + 1, (Short(data, start + 6) & 0x7fff) / 15d);
                        if (type is not (0xFD or 0x203 or 0x27E or 0xBD or 0x205 or 0x6 or 0x204)) continue;
                        var row = Short(data, start) + 1;
                        var col = Short(data, start + 2) + 1;
                        var value = start + 6;
                        switch (type)
                        {
                            case 0xFD: Add(strings[Int(data, value)], "str"); break;
                            case 0x203: Add(Number(BitConverter.ToDouble(data, value))); break;
                            case 0x27E: Add(Rk(Int(data, value))); break;
                            case 0xBD:
                                for (var i = start + 4; i + 6 <= end - 2; i += 6) Add(Rk(Int(data, i + 2)));
                                break;
                            case 0x205: Add(data[value].ToString(), data[value + 1] == 0 ? "b" : "e"); break;
                            case 0x204:
                                var wide = (data[value + 2] & 1) != 0;
                                Add((wide ? Encoding.Unicode : Encoding.Latin1).GetString(data, value + 3,
                                    Short(data, value) * (wide ? 2 : 1)), "str");
                                break;
                            case 0x6:
                                var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data.AsSpan(start + 22, end - start - 22)));
                                var formula = "BIFF8 · SHA-256 " + digest;
                                if (Short(data, value + 6) != 65535)
                                    Add(Number(BitConverter.ToDouble(data, value)), "n", formula);
                                else if (data[value] == 0)
                                {
                                    if (!Next(out var resultType, out var text, out var stop) || resultType != 0x207)
                                        throw Unsupported();
                                    var utf16 = (data[text + 2] & 1) != 0;
                                    var length = Short(data, text) * (utf16 ? 2 : 1);
                                    if (length > stop - text - 3) throw Unsupported();
                                    Add((utf16 ? Encoding.Unicode : Encoding.Latin1).GetString(data, text + 3, length), "str", formula);
                                }
                                else if (data[value] is 1 or 2)
                                    Add(data[value + 2].ToString(), data[value] == 1 ? "b" : "e", formula);
                                else Add(null, "n", formula);
                                break;
                        }

                        void Add(string text, string kind = "n", string formula = null)
                        {
                            if (--remaining < 0) throw new OfficePreviewException(_old, "CountLimit");
                            if ((budget -= text?.Length ?? 0) < 0) throw new OfficePreviewException(_old, "ExpandedLimit");
                            sheet.Add((row, col++), new(kind, text, formula, null));
                        }
                    }
                }
                return result;

                bool Next(out int type, out int start, out int end)
                {
                    _token.ThrowIfCancellationRequested();
                    if (--records < 0) throw new OfficePreviewException(_old, "CountLimit");
                    type = Short(data, p);
                    start = p + 4;
                    end = checked(start + Short(data, p + 2));
                    if (end > data.Length) throw new InvalidDataException();
                    p = end;
                    return type != 10;
                }

                static string Number(double n) => n.ToString("R", CultureInfo.InvariantCulture);
                static string Rk(int rk)
                {
                    var value = (rk & 2) != 0 ? rk >> 2 : BitConverter.Int64BitsToDouble((long)(rk & ~3) << 32);
                    return Number((rk & 1) != 0 ? value / 100 : value);
                }
            }
        }
    }
}
