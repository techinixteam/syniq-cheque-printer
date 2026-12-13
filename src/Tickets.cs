using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Printing;
using System.Security;
using System.Text;
using System.Xml;

namespace Syniq.ChequePrinter
{
    /// <summary>Where the leaf's content goes on the sheet the real printer will actually use (XPS units, 1/96 inch).</summary>
    internal sealed class Layout
    {
        public double PageWidth, PageHeight;   // the sheet as the content sees it (landscape: the long side across)
        public double LeafWidth, LeafHeight;
        public double X, Y;                    // the leaf's top-left corner on that sheet
        public bool Landscape;
        public double MediaWidthMm, MediaHeightMm;
        public string MediaName;

        public static double Mm(double mm) { return mm * 96.0 / 25.4; }
        public static double ToMm(double units) { return units * 25.4 / 96.0; }

        public string Describe()
        {
            return string.Format(CultureInfo.InvariantCulture,
                "sheet {0:0.#} x {1:0.#} mm ({2}{3}), leaf at {4:0.0} mm right, {5:0.0} mm down",
                MediaWidthMm, MediaHeightMm, Landscape ? "landscape" : "portrait",
                string.IsNullOrEmpty(MediaName) ? "" : ", " + MediaName, ToMm(X), ToMm(Y));
        }

        static double Align(string how, double space, double size, bool leadingIsEnd)
        {
            switch ((how ?? "").ToLowerInvariant())
            {
                case "center": return (space - size) / 2;
                case "start": return 0;
                case "end": return space - size;
                case "trailing": return leadingIsEnd ? 0 : space - size;
                default: return leadingIsEnd ? space - size : 0; // "leading"
            }
        }

        /// <summary>
        /// Places the leaf on the validated sheet. In landscape the leaf's long side runs along the feed and the
        /// edge that enters the printer first is the right-hand end of the landscape page (Windows turns landscape
        /// pages 90 degrees anticlockwise onto the sheet); across the feed most trays centre the paper.
        /// </summary>
        public static Layout For(PrintTicket validated, Settings s)
        {
            var l = new Layout();
            double mw = validated.PageMediaSize != null && validated.PageMediaSize.Width.HasValue ? validated.PageMediaSize.Width.Value : Mm(s.MediaWidthMm);
            double mh = validated.PageMediaSize != null && validated.PageMediaSize.Height.HasValue ? validated.PageMediaSize.Height.Value : Mm(s.MediaHeightMm);
            l.Landscape = validated.PageOrientation == PageOrientation.Landscape || validated.PageOrientation == PageOrientation.ReverseLandscape;
            l.MediaWidthMm = ToMm(mw);
            l.MediaHeightMm = ToMm(mh);
            l.MediaName = validated.PageMediaSize != null && validated.PageMediaSize.PageMediaSizeName.HasValue
                ? validated.PageMediaSize.PageMediaSizeName.Value.ToString() : "";
            l.PageWidth = l.Landscape ? mh : mw;
            l.PageHeight = l.Landscape ? mw : mh;
            l.LeafWidth = Mm(s.LeafWidthMm);
            l.LeafHeight = Mm(s.LeafHeightMm);
            if (l.Landscape)
            {
                l.X = Align(s.AlongAlign, l.PageWidth, l.LeafWidth, true);
                l.Y = Align(s.AcrossAlign, l.PageHeight, l.LeafHeight, false);
            }
            else
            {
                l.X = Align(s.AcrossAlign, l.PageWidth, l.LeafWidth, false);
                l.Y = Align(s.AlongAlign, l.PageHeight, l.LeafHeight, false);
            }
            l.X += Mm(s.OffsetRightMm);
            l.Y += Mm(s.OffsetDownMm);
            return l;
        }
    }

    internal static class Tickets
    {
        const string XsiNs = "http://www.w3.org/2001/XMLSchema-instance";
        const string XsdNs = "http://www.w3.org/2001/XMLSchema";

        static string I(double v) { return ((long)Math.Round(v)).ToString(CultureInfo.InvariantCulture); }

        /// <summary>The ticket the settings ask for, in the driver's own vocabulary (unvalidated).</summary>
        public static string BuildDelta(PrinterCaps caps, Settings s)
        {
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?><psf:PrintTicket");
            bool psf = false, psk = false, xsi = false, xsd = false;
            foreach (var kv in caps.Namespaces)
            {
                sb.Append(" xmlns:").Append(kv.Key).Append("=\"").Append(SecurityElement.Escape(kv.Value)).Append('"');
                if (kv.Key == "psf") psf = true;
                if (kv.Key == "psk") psk = true;
                if (kv.Key == "xsi") xsi = true;
                if (kv.Key == "xsd") xsd = true;
            }
            if (!psf) sb.Append(" xmlns:psf=\"" + PrinterCaps.PsfNs + "\"");
            if (!psk) sb.Append(" xmlns:psk=\"" + PrinterCaps.PskNs + "\"");
            if (!xsi) sb.Append(" xmlns:xsi=\"" + XsiNs + "\"");
            if (!xsd) sb.Append(" xmlns:xsd=\"" + XsdNs + "\"");
            sb.Append(" version=\"1\">");

            if (s.IsCustomMedia)
            {
                sb.Append("<psf:Feature name=\"psk:PageMediaSize\"><psf:Option name=\"psk:CustomMediaSize\">")
                  .Append("<psf:ScoredProperty name=\"psk:MediaSizeWidth\"><psf:ParameterRef name=\"psk:PageMediaSizeMediaSizeWidth\"/></psf:ScoredProperty>")
                  .Append("<psf:ScoredProperty name=\"psk:MediaSizeHeight\"><psf:ParameterRef name=\"psk:PageMediaSizeMediaSizeHeight\"/></psf:ScoredProperty>")
                  .Append("</psf:Option></psf:Feature>");
                sb.Append(ParamInit("psk:PageMediaSizeMediaSizeWidth", I(s.MediaWidthMm * 1000)));
                sb.Append(ParamInit("psk:PageMediaSizeMediaSizeHeight", I(s.MediaHeightMm * 1000)));
            }
            else if (!string.IsNullOrEmpty(s.MediaOption))
            {
                sb.Append(Feature("psk:PageMediaSize", s.MediaOption));
            }
            if (caps.HasLandscape || !s.Landscape) sb.Append(Feature("psk:PageOrientation", s.Landscape ? "psk:Landscape" : "psk:Portrait"));
            if (!string.IsNullOrEmpty(s.BinFeature) && !string.IsNullOrEmpty(s.BinOption)) sb.Append(Feature(s.BinFeature, s.BinOption));
            if (caps.HasScalingNone) sb.Append(Feature("psk:PageScaling", "psk:None"));
            if (caps.HasCopies) sb.Append(ParamInit("psk:JobCopiesAllDocuments", "1"));
            // One leaf, one side, one page on it: the printer's own defaults must not apply (the HP M281fdw's default
            // is two-sided, which would send the leaf round the duplexer).
            foreach (string f in DuplexFeatures)
                if (caps.Has(f, "psk:OneSided")) sb.Append(Feature(f, "psk:OneSided"));
            foreach (string f in NUpFeatures)
                if (caps.HasFeature(f)) sb.Append(ScoredOne(f, "psk:PagesPerSheet"));
            if (caps.HasFeature(PosterFeature)) sb.Append(ScoredOne(PosterFeature, "psk:SheetsPerPage"));
            foreach (string f in BindingFeatures)
                if (caps.Has(f, "psk:None")) sb.Append(Feature(f, "psk:None"));
            // A driver's own "turn every page round" (HP: "Rotate by 180 degrees", e.g. set in Printing Defaults for
            // envelopes) would put the cheque upside down on the leaf.
            foreach (string f in caps.FeaturesEndingWith("Rotate180"))
            {
                string off = caps.OptionNamed(f, NoRotation);
                if (off != null) sb.Append(Feature(f, off));
            }
            sb.Append("</psf:PrintTicket>");
            return sb.ToString();
        }

        /// <summary>How drivers name "not turned" in their own rotate-180 features (HP V4: NoRotation, HP v3: False).</summary>
        static readonly string[] NoRotation = { "NoRotation", "False", "Off", "None" };
        /// <summary>Watermark kinds: the Print Schema's, and HP's own picture watermark.</summary>
        static readonly string[] WatermarkKinds = { "Text", "BitmapImage", "Image" };

        static readonly string[] DuplexFeatures = { "psk:JobDuplexAllDocumentsContiguously", "psk:DocumentDuplex" };
        static readonly string[] NUpFeatures = { "psk:JobNUpAllDocumentsContiguously", "psk:DocumentNUp" };
        const string PosterFeature = "psk:PagePoster";
        static readonly string[] BindingFeatures = { "psk:JobBindAllDocuments", "psk:DocumentBinding" };

        /// <summary>A feature whose option is told by a number, not a name (pages per sheet = 1, sheets per page = 1).</summary>
        static string ScoredOne(string feature, string property)
        {
            return "<psf:Feature name=\"" + feature + "\"><psf:Option><psf:ScoredProperty name=\"" + property
                + "\"><psf:Value xsi:type=\"xsd:integer\">1</psf:Value></psf:ScoredProperty></psf:Option></psf:Feature>";
        }

        static string Feature(string feature, string option)
        {
            return "<psf:Feature name=\"" + SecurityElement.Escape(feature) + "\"><psf:Option name=\"" + SecurityElement.Escape(option) + "\"/></psf:Feature>";
        }

        static string ParamInit(string name, string value)
        {
            return "<psf:ParameterInit name=\"" + name + "\"><psf:Value xsi:type=\"xsd:integer\">" + value + "</psf:Value></psf:ParameterInit>";
        }

        /// <summary>
        /// The settings' ticket, merged into the printer's defaults (not the signed-in user's own preferences, which
        /// may add a watermark or turn pages round) and validated by its driver.
        /// </summary>
        public static PrintTicket Validated(PrintQueue queue, PrinterCaps caps, Settings s)
        {
            PrintTicket delta;
            using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(BuildDelta(caps, s)))) delta = new PrintTicket(ms);
            PrintTicket baseline = queue.DefaultPrintTicket ?? queue.UserPrintTicket;
            ValidationResult r = queue.MergeAndValidatePrintTicket(baseline, delta);
            return r.ValidatedPrintTicket;
        }

        public static string Xml(PrintTicket t)
        {
            using (var ms = t.GetXmlStream())
            using (var sr = new StreamReader(ms, Encoding.UTF8)) return sr.ReadToEnd();
        }

        /// <summary>
        /// Drivers drop what they do not like without saying so (an HP v3 driver turns psk:Manual into AutoSelect and a
        /// too-small custom size into A4, and still reports "no conflict"), and a printer's own Printing Defaults can add
        /// a watermark or turn pages round. Returns null when the validated ticket prints the cheque as set, else what
        /// would be different.
        /// </summary>
        public static string Check(PrintTicket validated, PrinterCaps caps, Settings s)
        {
            string fix;
            return Check(validated, caps, s, out fix);
        }

        /// <summary>As Check; fix says what the user can do about it (null when nothing is wrong).</summary>
        public static string Check(PrintTicket validated, PrinterCaps caps, Settings s, out string fix)
        {
            var changed = new List<string>();   // what the settings window chose: paper, orientation, tray
            var added = new List<string>();     // what comes from the printer's own defaults
            if (s.MediaWidthMm > 0 && s.MediaHeightMm > 0)
            {
                PageMediaSize m = validated.PageMediaSize;
                double w = m != null && m.Width.HasValue ? Layout.ToMm(m.Width.Value) : 0;
                double h = m != null && m.Height.HasValue ? Layout.ToMm(m.Height.Value) : 0;
                if (Math.Abs(w - s.MediaWidthMm) > 0.6 || Math.Abs(h - s.MediaHeightMm) > 0.6)
                    changed.Add(string.Format(CultureInfo.InvariantCulture, "paper {0:0.#} x {1:0.#} mm instead of {2:0.#} x {3:0.#} mm", w, h, s.MediaWidthMm, s.MediaHeightMm));
            }
            if (caps.HasLandscape)
            {
                // Exactly: the layout assumes the page is not also turned upside down.
                PageOrientation want = s.Landscape ? PageOrientation.Landscape : PageOrientation.Portrait;
                if (validated.PageOrientation != want) changed.Add(OrientationText(validated.PageOrientation) + " instead of " + OrientationText(want));
            }
            string xml = Xml(validated);
            if (!string.IsNullOrEmpty(s.BinFeature) && !string.IsNullOrEmpty(s.BinOption))
            {
                string got = SelectedOption(xml, Resolve(s.BinFeature, caps.Namespaces));
                if (got != Resolve(s.BinOption, caps.Namespaces))
                    changed.Add("tray \"" + (got == null ? "none" : got.Substring(got.IndexOf('}') + 1)) + "\" instead of \"" + (string.IsNullOrEmpty(s.BinDisplay) ? s.BinOption : s.BinDisplay) + "\"");
            }
            string oneSided = Resolve("psk:OneSided", caps.Namespaces), none = Resolve("psk:None", caps.Namespaces);
            foreach (string f in DuplexFeatures)
            {
                string got = SelectedOption(xml, Resolve(f, caps.Namespaces));
                if (got != null && got != oneSided) { added.Add("two-sided printing"); break; }
            }
            foreach (string f in NUpFeatures)
            {
                string n = ScoredValue(xml, Resolve(f, caps.Namespaces), Resolve("psk:PagesPerSheet", caps.Namespaces));
                if (n != null && n.Trim() != "1") { added.Add(n.Trim() + " pages per sheet"); break; }
            }
            string sheets = ScoredValue(xml, Resolve(PosterFeature, caps.Namespaces), Resolve("psk:SheetsPerPage", caps.Namespaces));
            if (sheets != null && sheets.Trim() != "1") added.Add("poster printing");
            foreach (string f in BindingFeatures)
            {
                string got = SelectedOption(xml, Resolve(f, caps.Namespaces));
                if (got != null && got != none) { added.Add("booklet printing"); break; }
            }
            foreach (string f in caps.FeaturesEndingWith("Rotate180"))
            {
                string off = caps.OptionNamed(f, NoRotation);
                if (off == null) continue; // not known how this driver says "not turned": BuildDelta did not set it either
                string got = SelectedOption(xml, Resolve(f, caps.Namespaces));
                if (got != null && got != Resolve(off, caps.Namespaces)) { added.Add("every page turned 180 degrees"); break; }
            }
            XmlElement mark = SelectedOptionElement(xml, Resolve("psk:PageWatermark", caps.Namespaces));
            if (mark != null && (IsOneOf(LocalOf(mark.GetAttribute("name")), WatermarkKinds) || HasScoredProperty(mark))) added.Add("a watermark");

            if (changed.Count + added.Count == 0) { fix = null; return null; }
            var fixes = new List<string>();
            if (changed.Count > 0) fixes.Add("Choose another paper tray or paper size in Syniq Cheque Printer settings and press Save.");
            if (added.Count > 0)
                fixes.Add("Turn " + (added.Count == 1 ? "that" : "those") + " off in the printer's own Printing Defaults (Printers & scanners > \""
                    + s.Printer + "\" > Printer properties > Advanced > Printing Defaults), then try again.");
            fix = string.Join(" ", fixes.ToArray());
            changed.AddRange(added);
            return string.Join("; ", changed.ToArray());
        }

        static string OrientationText(PageOrientation? o)
        {
            if (o == PageOrientation.Landscape) return "landscape";
            if (o == PageOrientation.ReverseLandscape) return "landscape turned upside down";
            if (o == PageOrientation.Portrait) return "portrait";
            if (o == PageOrientation.ReversePortrait) return "portrait turned upside down";
            return o.HasValue ? o.Value.ToString() : "no orientation";
        }

        static string LocalOf(string qname) { return qname.Substring(qname.IndexOf(':') + 1); }

        static bool IsOneOf(string value, string[] names)
        {
            foreach (string n in names) if (string.Equals(value, n, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        static bool HasScoredProperty(XmlElement option)
        {
            foreach (XmlNode n in option.ChildNodes)
            {
                var p = n as XmlElement;
                if (p != null && p.LocalName == "ScoredProperty" && p.NamespaceURI == PrinterCaps.PsfNs) return true;
            }
            return false;
        }

        /// <summary>The value of a ScoredProperty of the option the ticket selects for a feature, or null.</summary>
        static string ScoredValue(string ticketXml, string feature, string property)
        {
            var doc = new XmlDocument();
            doc.LoadXml(ticketXml);
            foreach (XmlElement f in doc.GetElementsByTagName("Feature", PrinterCaps.PsfNs))
            {
                if (Resolve(f.GetAttribute("name"), f) != feature) continue;
                foreach (XmlNode n in f.ChildNodes)
                {
                    var o = n as XmlElement;
                    if (o == null || o.LocalName != "Option" || o.NamespaceURI != PrinterCaps.PsfNs) continue;
                    foreach (XmlNode pn in o.ChildNodes)
                    {
                        var p = pn as XmlElement;
                        if (p == null || p.LocalName != "ScoredProperty" || Resolve(p.GetAttribute("name"), p) != property) continue;
                        foreach (XmlNode vn in p.ChildNodes)
                        {
                            var v = vn as XmlElement;
                            if (v != null && v.LocalName == "Value") return v.InnerText;
                        }
                    }
                    return null;
                }
            }
            return null;
        }

        /// <summary>"prefix:name" as "{namespace}name", with the prefixes of the printer's capabilities.</summary>
        static string Resolve(string qname, Dictionary<string, string> ns)
        {
            int c = qname.IndexOf(':');
            string uri;
            if (c < 0 || !ns.TryGetValue(qname.Substring(0, c), out uri)) return qname;
            return "{" + uri + "}" + qname.Substring(c + 1);
        }

        static string Resolve(string qname, XmlElement scope)
        {
            int c = qname.IndexOf(':');
            if (c < 0) return qname;
            return "{" + scope.GetNamespaceOfPrefix(qname.Substring(0, c)) + "}" + qname.Substring(c + 1);
        }

        /// <summary>The option the ticket selects for a feature ("{namespace}name" on both sides), or null.</summary>
        static string SelectedOption(string ticketXml, string feature)
        {
            XmlElement o = SelectedOptionElement(ticketXml, feature);
            return o == null ? null : Resolve(o.GetAttribute("name"), o);
        }

        /// <summary>The Option element the ticket selects for a feature ("{namespace}name"), or null.</summary>
        static XmlElement SelectedOptionElement(string ticketXml, string feature)
        {
            var doc = new XmlDocument();
            doc.LoadXml(ticketXml);
            foreach (XmlElement f in doc.GetElementsByTagName("Feature", PrinterCaps.PsfNs))
            {
                if (Resolve(f.GetAttribute("name"), f) != feature) continue;
                foreach (XmlNode n in f.ChildNodes)
                {
                    var o = n as XmlElement;
                    if (o != null && o.LocalName == "Option" && o.NamespaceURI == PrinterCaps.PsfNs) return o;
                }
            }
            return null;
        }
    }
}
