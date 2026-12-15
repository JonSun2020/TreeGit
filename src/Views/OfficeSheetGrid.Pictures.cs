using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;

using SourceGit.Models;

namespace SourceGit.Views
{
    internal sealed partial class OfficeSheetGrid
    {
        private sealed record Placement(int Index, SheetImage Image, int Line, double X);
        private readonly List<Placement>[] _pictures = [[], []];
        private readonly Dictionary<byte[], Bitmap> _images = [];
        private readonly ILookup<string, OfficeRow> _pictureTracks;

        // Additional blank rows are only for the canvas. Keep the original list indices
        // intact so they can never count as differences or become navigation targets.
        private IEnumerable<int> WithPictureTracks(ref OfficeRow[] source)
        {
            if (!source.Any(r => r.Kind == "Picture")) return Enumerable.Range(0, source.Length);
            var items = source.ToList();
            var order = new List<int>();
            foreach (var sheet in Enumerable.Range(0, items.Count).GroupBy(i => items[i].Group))
            {
                var indices = sheet.ToList();
                if (indices.Any(i => items[i].Kind == "Picture"))
                {
                    var occupied = indices.Where(i => items[i].Kind != "Gap").Select(i => items[i].Line).ToHashSet();
                    foreach (var track in _pictureTracks[sheet.Key])
                    {
                        if (!occupied.Add(track.Line)) continue;
                        indices.Add(items.Count);
                        items.Add(track);
                    }
                    indices.RemoveAll(i => items[i].Kind == "Gap" && occupied.Contains(items[i].Line));
                }
                order.AddRange(indices.OrderBy(i => items[i].Line));
            }
            source = items.ToArray();
            return order;
        }

        private void PositionPictures()
        {
            for (var side = 0; side < (_single ? 1 : 2); side++)
            {
                var list = _pictures[side];
                list.Clear();
                if (!_items.Any(r => r.Kind == "Picture")) continue;
                var lines = new Dictionary<(string, int), int>();
                for (var n = 0; n < _lines.Count; n++)
                {
                    var (start, header) = _lines[n];
                    var row = _items[start];
                    if (!header && row.Kind != "Gap") lines[(row.Group, side == 0 ? row.OldRow : row.NewRow)] = n;
                }
                for (var i = 0; i < _items.Length; i++)
                {
                    var row = _items[i];
                    var pic = side == 0 ? row.OldPicture : row.NewPicture;
                    if (pic == null || !lines.TryGetValue((row.Group, pic.Row), out var line)) continue;
                    var col = Array.FindIndex(_columns[row.Group], c => (side == 0 ? c.OldColumn : c.NewColumn) == pic.Column);
                    if (col >= 0) list.Add(new(i, pic, line, _edges[row.Group][side][col] + pic.X));
                }
                list.Sort((a, b) => a.Image.Order.CompareTo(b.Image.Order));
            }
        }

        private Rect PictureBounds(Placement p, int side)
        {
            var width = _edges[_items[p.Index].Group][side][^1];
            var scroll = Math.Min(_horizontal.Value(side), Math.Max(0, width - Across(side)));
            return new Rect(Gutter + p.X - scroll,
                Header + _rows[side][p.Line] + p.Image.Y - Map(_rows, side, _vertical.Value, Page),
                p.Image.Width, p.Image.Height);
        }

        private void RevealPicture(int index)
        {
            var x = _horizontal.Offset;
            var y = _vertical.Value;
            for (var side = 0; side < (_single ? 1 : 2); side++)
            {
                var p = _pictures[side].Find(item => item.Index == index);
                if (p == null) continue;
                var top = _rows[2][p.Line] + p.Image.Y;
                var width = Across(side);
                x = Math.Clamp(x, p.X - Math.Max(0, width - p.Image.Width), p.X);
                y = Math.Clamp(y, top - Math.Max(0, Page - p.Image.Height), top);
            }
            _horizontal.ScrollTo(x);
            _vertical.Value = Math.Clamp(y, 0, _vertical.Maximum);
        }

        private void DrawPictures(DrawingContext dc, int side, double offset, double width, Pen focus, IBrush background, IBrush ink)
        {
            if (_pictures[side].Count == 0) return;
            var view = new Rect(offset + Gutter, Header, width, Page);
            using var clip = dc.PushClip(view);
            foreach (var p in _pictures[side])
            {
                var rect = PictureBounds(p, side).Translate(new Vector(offset, 0));
                if (!rect.Intersects(view)) continue;
                if (p.Image.Bytes is { } bytes)
                {
                    if (!_images.TryGetValue(bytes, out var bitmap))
                    {
                        using var stream = new MemoryStream(bytes, false);
                        _images.Add(bytes, bitmap = new Bitmap(stream));
                    }
                    dc.DrawImage(bitmap, rect);
                }
                else
                {
                    using var box = dc.PushClip(rect);
                    dc.FillRectangle(background, rect);
                    dc.DrawText(new FormattedText(App.Text("Office.NoThumbnail"), CultureInfo.CurrentCulture,
                        FlowDirection.LeftToRight, new Typeface(FontFamily.Default), 12, ink), rect.TopLeft);
                }
                if (_items[p.Index].Changed)
                    dc.DrawRectangle(null, p.Index == _selected ? focus : new Pen(focus.Brush, 1, DashStyle.Dash), rect);
                else if (p.Index == _selected)
                    dc.DrawRectangle(null, new Pen(ink, 1), rect);
            }
        }

        private void ReleaseImages()
        {
            foreach (var bitmap in _images.Values) bitmap.Dispose();
            _images.Clear();
        }
    }
}
