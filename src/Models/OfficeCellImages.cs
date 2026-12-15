using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;

namespace SourceGit.Models
{
    internal static partial class OfficeComparison
    {
        private sealed partial class Package
        {
            private Dictionary<int, string> _richPictures;
            private Dictionary<string, string> _wpsPictures;

            private bool TryCellImage(Sheet sheet, (int Row, int Column) cell, XElement element, string formula)
            {
                string path = null;
                if (element.Attribute("vm") is { } metadata)
                {
                    _richPictures ??= RichPictures();
                    _richPictures.TryGetValue((int)metadata, out path);
                }
                if (path == null && formula != null)
                {
                    var text = formula.AsSpan().TrimStart();
                    if (text.StartsWith("_xlfn.", StringComparison.OrdinalIgnoreCase)) text = text[6..];
                    if (!text.StartsWith("DISPIMG(", StringComparison.OrdinalIgnoreCase)) return false;
                    text = text[8..].TrimStart();
                    if (text.Length < 3 || text[0] != '"') return false;
                    var length = text[1..].IndexOf('"');
                    if (length <= 0) return false;
                    _wpsPictures ??= WpsPictures();
                    _wpsPictures.TryGetValue(text.Slice(1, length).ToString(), out path);
                }
                if (path == null) return false;
                if (++_drawingCount > 500) throw new OfficePreviewException(old, "DrawingLimit");
                var picture = ReadPicture(path, true);
                var width = sheet.Layout.Width(cell.Column);
                var height = sheet.Layout.Height(cell.Row);
                var w = Math.Min(width, height * picture.AspectRatio);
                var h = w / picture.AspectRatio;
                sheet.Pictures.Add(new(cell.Row, cell.Column, (width - w) / 2, (height - h) / 2, w, h,
                    cell.Row, cell.Column, picture.Digest, picture.Thumbnail, sheet.Pictures.Count));
                return true;
            }

            private Dictionary<string, string> ImageLinks(string part) =>
                Relationships(part).Where(r => r.Type == "image").ToDictionary(r => r.Id, r => r.Part);

            private Dictionary<string, string> WpsPictures()
            {
                const string part = "xl/cellimages.xml";
                var result = new Dictionary<string, string>();
                var links = ImageLinks(part);
                foreach (var pic in Elements(part, "cellImages", true).Descendants().Where(e => e.Name.LocalName == "pic"))
                {
                    var name = pic.Descendants().FirstOrDefault(e => e.Name.LocalName == "cNvPr");
                    var blip = pic.Descendants().FirstOrDefault(e => e.Name.LocalName == "blip");
                    if (name != null && blip != null && links.TryGetValue(Attribute(blip, "embed"), out var path))
                        result[Attribute(name, "name")] = path;
                }
                return result;
            }

            // vm -> value metadata -> future metadata -> rich value -> local image relationship.
            // Non-image rich values retain their ordinary cell value.
            private Dictionary<int, string> RichPictures()
            {
                const string folder = "xl/richData/";
                const string rels = folder + "richValueRel.xml";
                var result = new Dictionary<int, string>();
                var meta = Elements("xl/metadata.xml", "metadata", true).SingleOrDefault();
                var rich = meta?.Elements().FirstOrDefault(e => e.Name.LocalName == "futureMetadata" && Attribute(e, "name") == "XLRICHVALUE");
                if (rich == null || _zip.GetEntry(rels) == null) return result;
                var links = ImageLinks(rels);
                var media = Children(Elements(rels, "richValueRels").Single(), "rel")
                    .Select(e => links.GetValueOrDefault(Attribute(e, "id"))).ToArray();
                var keys = Children(Elements(folder + "rdrichvaluestructure.xml", "rvStructures").Single(), "s")
                    .Select(e => Attribute(e, "t") == "_localImage"
                        ? Array.FindIndex(e.Elements().ToArray(), k => Attribute(k, "n") == "_rvRel:LocalImageIdentifier") : -1).ToArray();
                var values = Children(Elements(folder + "rdrichvalue.xml", "rvData").Single(), "rv").ToArray();
                var indices = Children(rich, "bk")
                    .Select(e => (int?)e.Descendants().FirstOrDefault(d => d.Name.LocalName == "rvb")?.Attribute("i")).ToArray();
                var types = meta.Descendants().Where(e => e.Name.LocalName == "metadataType").Select(e => Attribute(e, "name")).ToArray();
                var vm = 0;
                foreach (var block in Children(meta, "valueMetadata").SelectMany(e => Children(e, "bk")))
                {
                    token.ThrowIfCancellationRequested();
                    vm++;
                    foreach (var rc in Children(block, "rc"))
                    {
                        if (types[(int)rc.Attribute("t") - 1] != "XLRICHVALUE" || indices[(int)rc.Attribute("v")] is not int index) continue;
                        var value = values[index];
                        var key = keys[(int)value.Attribute("s")];
                        if (key < 0) continue;
                        var rel = (int)Children(value, "v").ElementAt(key);
                        if (media[rel] != null) result[vm] = media[rel];
                    }
                }
                return result;

                static IEnumerable<XElement> Children(XElement node, string name) => node.Elements().Where(e => e.Name.LocalName == name);
            }
        }
    }
}
