using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace Syniq.ChequePrinter
{
    /// <summary>
    /// Turns the job Chrome printed to the cheque printer (an XPS package the size of the leaf) into one laid out for
    /// the real printer's sheet:
    ///  - OpenXPS markup (what Windows' XPS converter spools) becomes Microsoft XPS markup, which WPF prints;
    ///  - the print tickets of the virtual printer are dropped (the real printer gets its own);
    ///  - every page's content is wrapped in one Canvas that moves the leaf to where it sits on the sheet.
    /// </summary>
    internal static class XpsLeaf
    {
        const string OxpsNs = "http://schemas.openxps.org/oxps/v1.0";
        const string XpsNs = "http://schemas.microsoft.com/xps/2005/06";
        static readonly Regex PieceName = new Regex(@"^(.*)/\[(\d+)\](\.last)?\.piece$", RegexOptions.IgnoreCase);

        internal sealed class Result
        {
            public byte[] Package;
            public int Pages;
            public string Problem;
            public readonly List<string> Notes = new List<string>();
        }

        sealed class Part
        {
            public string Name;
            public readonly SortedDictionary<int, byte[]> Pieces = new SortedDictionary<int, byte[]>();
            public byte[] Data;
        }

        static string F(double v) { return v.ToString("0.####", CultureInfo.InvariantCulture); }

        public static Result Rewrite(byte[] package, Layout layout)
        {
            var res = new Result();
            var parts = new List<Part>();
            var byName = new Dictionary<string, Part>(StringComparer.OrdinalIgnoreCase);
            using (var src = new ZipArchive(new MemoryStream(package), ZipArchiveMode.Read))
            {
                foreach (ZipArchiveEntry e in src.Entries)
                {
                    if (e.FullName.EndsWith("/", StringComparison.Ordinal)) continue;
                    byte[] data;
                    using (var s = e.Open())
                    using (var ms = new MemoryStream())
                    {
                        s.CopyTo(ms);
                        data = ms.ToArray();
                    }
                    // A large part may be stored interleaved, as numbered pieces: put it back together.
                    Match m = PieceName.Match(e.FullName);
                    string name = m.Success ? m.Groups[1].Value : e.FullName;
                    Part p;
                    if (!byName.TryGetValue(name, out p))
                    {
                        p = new Part { Name = name };
                        byName[name] = p;
                        parts.Add(p);
                    }
                    if (m.Success) p.Pieces[int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture)] = data;
                    else p.Data = data;
                }
            }

            using (var outMs = new MemoryStream())
            {
                using (var dst = new ZipArchive(outMs, ZipArchiveMode.Create, true))
                {
                    foreach (Part p in parts)
                    {
                        byte[] data = p.Data ?? Join(p.Pieces.Values);
                        string lower = p.Name.ToLowerInvariant();
                        if (IsMarkup(lower))
                        {
                            Encoding enc;
                            string text = Decode(data, out enc).Replace(OxpsNs, XpsNs);
                            if (lower.EndsWith(".rels", StringComparison.Ordinal)) text = DropPrintTickets(text);
                            if (lower.EndsWith(".fpage", StringComparison.Ordinal))
                            {
                                text = PlacePage(text, layout, res);
                                if (res.Problem != null) return res;
                                res.Pages++;
                            }
                            data = Encode(text, enc);
                        }
                        ZipArchiveEntry ne = dst.CreateEntry(p.Name, CompressionLevel.Optimal);
                        using (var s = ne.Open()) s.Write(data, 0, data.Length);
                    }
                }
                if (res.Pages == 0)
                {
                    res.Problem = "The print had no pages.";
                    return res;
                }
                res.Package = outMs.ToArray();
            }
            return res;
        }

        static bool IsMarkup(string lower)
        {
            return lower.EndsWith(".fpage", StringComparison.Ordinal) || lower.EndsWith(".fdoc", StringComparison.Ordinal)
                || lower.EndsWith(".fdseq", StringComparison.Ordinal) || lower.EndsWith(".rels", StringComparison.Ordinal)
                || lower.EndsWith(".dict", StringComparison.Ordinal) || lower.EndsWith(".xaml", StringComparison.Ordinal)
                || lower.EndsWith(".struct", StringComparison.Ordinal) || lower.EndsWith(".frag", StringComparison.Ordinal);
        }

        static byte[] Join(IEnumerable<byte[]> pieces)
        {
            using (var ms = new MemoryStream())
            {
                foreach (byte[] b in pieces) ms.Write(b, 0, b.Length);
                return ms.ToArray();
            }
        }

        static string Decode(byte[] data, out Encoding enc)
        {
            if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0xFE) { enc = new UnicodeEncoding(false, true); return Encoding.Unicode.GetString(data, 2, data.Length - 2); }
            if (data.Length >= 2 && data[0] == 0xFE && data[1] == 0xFF) { enc = new UnicodeEncoding(true, true); return Encoding.BigEndianUnicode.GetString(data, 2, data.Length - 2); }
            if (data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF) { enc = new UTF8Encoding(true); return Encoding.UTF8.GetString(data, 3, data.Length - 3); }
            enc = new UTF8Encoding(false);
            return Encoding.UTF8.GetString(data);
        }

        static byte[] Encode(string text, Encoding enc)
        {
            byte[] bom = enc.GetPreamble(), body = enc.GetBytes(text);
            var all = new byte[bom.Length + body.Length];
            Buffer.BlockCopy(bom, 0, all, 0, bom.Length);
            Buffer.BlockCopy(body, 0, all, bom.Length, body.Length);
            return all;
        }

        /// <summary>The virtual printer's tickets name its own paper ("Syniq cheque" form); the real printer gets its own ticket.</summary>
        static string DropPrintTickets(string rels)
        {
            var doc = new XmlDocument { PreserveWhitespace = true };
            doc.LoadXml(rels);
            var drop = new List<XmlNode>();
            foreach (XmlNode n in doc.DocumentElement.ChildNodes)
            {
                var el = n as XmlElement;
                if (el != null && el.LocalName == "Relationship" && el.GetAttribute("Type").EndsWith("/printticket", StringComparison.OrdinalIgnoreCase)) drop.Add(el);
            }
            foreach (XmlNode n in drop) doc.DocumentElement.RemoveChild(n);
            return drop.Count == 0 ? rels : doc.OuterXml;
        }

        static double Num(string s)
        {
            double d;
            return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? d : 0;
        }

        static bool Near(double a, double b, double tol) { return Math.Abs(a - b) <= tol; }

        /// <summary>Wraps one page's content in a Canvas that puts the leaf at the layout's position on the sheet.</summary>
        static string PlacePage(string fpage, Layout layout, Result res)
        {
            var doc = new XmlDocument { PreserveWhitespace = true };
            doc.LoadXml(fpage);
            XmlElement root = doc.DocumentElement;
            if (root.LocalName != "FixedPage")
            {
                res.Problem = "The print is not a page Windows can read.";
                return fpage;
            }
            double w = Num(root.GetAttribute("Width")), h = Num(root.GetAttribute("Height"));
            double tol = Layout.Mm(1.2);
            double sx, sy, sw, sh;
            if (Near(w, layout.LeafWidth, tol) && Near(h, layout.LeafHeight, tol))
            {
                sx = 0; sy = 0; sw = w; sh = h;
            }
            else if (!FindLeafRect(root, layout, out sx, out sy, out sw, out sh))
            {
                if (Near(w, layout.LeafHeight, tol) && Near(h, layout.LeafWidth, tol))
                    res.Problem = "The cheque arrived turned on its side, so it was not printed. Print it again and, in Chrome's "
                        + "\"More settings\", keep Paper size \"" + Program.FormName + "\".";
                else
                    res.Problem = string.Format(CultureInfo.InvariantCulture,
                        "This print is {0:0} x {1:0} mm, not a {2:0} x {3:0} mm cheque, so it was not printed. Print the cheque again and keep Paper size \"{4}\".",
                        Layout.ToMm(w), Layout.ToMm(h), Layout.ToMm(layout.LeafWidth), Layout.ToMm(layout.LeafHeight), Program.FormName);
                return fpage;
            }
            else
            {
                res.Notes.Add(string.Format(CultureInfo.InvariantCulture,
                    "page was {0:0.#} x {1:0.#} mm; cheque found at {2:0.#},{3:0.#} mm, {4:0.#} mm wide",
                    Layout.ToMm(w), Layout.ToMm(h), Layout.ToMm(sx), Layout.ToMm(sy), Layout.ToMm(sw)));
            }

            double scale = Near(sw, layout.LeafWidth, Layout.Mm(0.3)) ? 1.0 : layout.LeafWidth / sw;
            string ns = root.NamespaceURI;
            XmlElement canvas = doc.CreateElement("Canvas", ns);
            canvas.SetAttribute("RenderTransform", F(scale) + ",0,0," + F(scale) + "," + F(layout.X - scale * sx) + "," + F(layout.Y - scale * sy));
            canvas.SetAttribute("Clip", "M " + F(sx) + "," + F(sy) + " L " + F(sx + sw) + "," + F(sy) + " " + F(sx + sw) + "," + F(sy + sh) + " " + F(sx) + "," + F(sy + sh) + " Z");
            var move = new List<XmlNode>();
            foreach (XmlNode n in root.ChildNodes)
            {
                var el = n as XmlElement;
                if (el != null && el.LocalName == "FixedPage.Resources") continue;
                move.Add(n);
            }
            foreach (XmlNode n in move)
            {
                root.RemoveChild(n);
                canvas.AppendChild(n);
            }
            root.AppendChild(canvas);
            root.SetAttribute("Width", F(layout.PageWidth));
            root.SetAttribute("Height", F(layout.PageHeight));
            root.RemoveAttribute("ContentBox");
            root.RemoveAttribute("BleedBox");
            return doc.OuterXml;
        }

        /// <summary>
        /// When the page is not the leaf's size (Chrome was told another paper), Chrome still draws the cheque inside one
        /// clipped Canvas the size of the PDF page: find that rectangle, in page coordinates, if its shape is the leaf's.
        /// </summary>
        static bool FindLeafRect(XmlElement root, Layout layout, out double x, out double y, out double w, out double h)
        {
            // A clipped Canvas first (how Chrome's pages come through the XPS Document Writer); then any other clipped
            // element - through the Print To PDF stand-in, Windows' converter (MXDC) also puts clips straight on a Path
            // or Glyphs element (2026-12-13).
            return FindLeafRect(root, layout, true, out x, out y, out w, out h) || FindLeafRect(root, layout, false, out x, out y, out w, out h);
        }

        static bool FindLeafRect(XmlElement root, Layout layout, bool canvases, out double x, out double y, out double w, out double h)
        {
            x = y = w = h = 0;
            double want = layout.LeafWidth / layout.LeafHeight;
            foreach (XmlNode n in root.GetElementsByTagName("*"))
            {
                var c = n as XmlElement;
                if (c == null || c == root || (c.LocalName == "Canvas") != canvases || !c.HasAttribute("Clip")) continue;
                string clip = c.GetAttribute("Clip");
                double cx, cy, cw, ch;
                if (!RectOf(clip, out cx, out cy, out cw, out ch)) continue;
                if (!ToPage(c, root, ref cx, ref cy, ref cw, ref ch)) continue;
                if (cw < layout.LeafWidth * 0.5 || ch <= 0) continue;
                // Chrome scales evenly, so a scaled cheque keeps the leaf's shape to within rounding; a cheque of another
                // size (160 x 70 is 1.7 % off 172 x 74) must not be stretched onto this leaf.
                if (Math.Abs(cw / ch - want) > want * 0.005) continue;
                x = cx; y = cy; w = cw; h = ch;
                return true;
            }
            return false;
        }

        static bool RectOf(string path, out double x, out double y, out double w, out double h)
        {
            x = y = w = h = 0;
            if (string.IsNullOrEmpty(path)) return false;
            string body = path.Trim();
            if (body.StartsWith("F1", StringComparison.OrdinalIgnoreCase) || body.StartsWith("F0", StringComparison.OrdinalIgnoreCase)) body = body.Substring(2);
            if (Regex.IsMatch(body, "[^MLZmlz0-9.,\\s\\-eE]")) return false; // curves etc.: not a plain rectangle
            string[] tok = Regex.Split(body.Replace("M", " ").Replace("m", " ").Replace("L", " ").Replace("l", " ").Replace("Z", " ").Replace("z", " ").Trim(), "[\\s,]+");
            if (tok.Length != 8 && tok.Length != 10) return false;
            var xs = new List<double>();
            var ys = new List<double>();
            for (int i = 0; i + 1 < tok.Length; i += 2)
            {
                xs.Add(Num(tok[i]));
                ys.Add(Num(tok[i + 1]));
            }
            double x0 = Min(xs), x1 = Max(xs), y0 = Min(ys), y1 = Max(ys);
            foreach (double v in xs) if (!Near(v, x0, 0.6) && !Near(v, x1, 0.6)) return false;
            foreach (double v in ys) if (!Near(v, y0, 0.6) && !Near(v, y1, 0.6)) return false;
            x = x0; y = y0; w = x1 - x0; h = y1 - y0;
            return w > 0 && h > 0;
        }

        /// <summary>Applies the Canvas's own and its ancestors' simple (matrix) RenderTransforms to a rectangle.</summary>
        static bool ToPage(XmlElement canvas, XmlElement root, ref double x, ref double y, ref double w, ref double h)
        {
            for (XmlElement e = canvas; e != null && e != root; e = e.ParentNode as XmlElement)
            {
                foreach (XmlNode child in e.ChildNodes)
                {
                    var ce = child as XmlElement;
                    if (ce != null && ce.LocalName.EndsWith(".RenderTransform", StringComparison.Ordinal)) return false;
                }
                string t = e.GetAttribute("RenderTransform");
                if (string.IsNullOrEmpty(t)) continue;
                string[] m = t.Split(',');
                if (m.Length != 6) return false;
                double a = Num(m[0]), b = Num(m[1]), c = Num(m[2]), d = Num(m[3]), ox = Num(m[4]), oy = Num(m[5]);
                if (Math.Abs(b) > 1e-6 || Math.Abs(c) > 1e-6 || a <= 0 || d <= 0) return false;
                x = a * x + ox; y = d * y + oy; w = a * w; h = d * h;
            }
            return true;
        }

        static double Min(List<double> v) { double m = double.MaxValue; foreach (double d in v) if (d < m) m = d; return m; }
        static double Max(List<double> v) { double m = double.MinValue; foreach (double d in v) if (d > m) m = d; return m; }
    }
}
