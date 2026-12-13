using System;
using System.Collections.Generic;
using System.Globalization;
using System.Printing;
using System.Xml;

namespace Syniq.ChequePrinter
{
    internal sealed class MediaChoice
    {
        public string Option;
        public string Display;
        public double WidthMm;
        public double HeightMm;
        public override string ToString() { return Display; }
    }

    internal sealed class BinChoice
    {
        public string Feature;
        public string Option;
        public string Display;
        public override string ToString() { return Display; }
    }

    internal static class Queues
    {
        /// <summary>A print queue by its full name: a local printer, or a connection "\\server\printer".</summary>
        public static PrintQueue Open(string name)
        {
            if (name.StartsWith(@"\\", StringComparison.Ordinal))
            {
                int i = name.IndexOf('\\', 2);
                if (i > 2) return new PrintServer(name.Substring(0, i)).GetPrintQueue(name.Substring(i + 1));
            }
            return new LocalPrintServer().GetPrintQueue(name);
        }
    }

    /// <summary>
    /// What a printer's driver says it can do (its PrintCapabilities): its named paper sizes, whether it takes a
    /// custom size and within which limits, its trays, landscape. Read once per job or per settings change.
    /// </summary>
    internal sealed class PrinterCaps
    {
        public const string PsfNs = "http://schemas.microsoft.com/windows/2003/08/printing/printschemaframework";
        public const string PskNs = "http://schemas.microsoft.com/windows/2003/08/printing/printschemakeywords";
        public const string CustomOption = "psk:CustomMediaSize";

        public string Printer;
        public readonly List<MediaChoice> Media = new List<MediaChoice>();
        public bool CustomSupported;
        public double CustomMinW, CustomMaxW, CustomMinH, CustomMaxH;
        public readonly List<BinChoice> Bins = new List<BinChoice>();
        public bool HasLandscape;
        public bool HasCopies;
        public bool HasScalingNone;
        /// <summary>The namespace prefixes the driver uses (psk, psf, its own ns0000 ...), so a ticket can name its options.</summary>
        public readonly Dictionary<string, string> Namespaces = new Dictionary<string, string>();
        /// <summary>Every "feature|option" pair the driver offers (prefixed names, as in its capabilities).</summary>
        readonly HashSet<string> options = new HashSet<string>(StringComparer.Ordinal);
        readonly HashSet<string> features = new HashSet<string>(StringComparer.Ordinal);

        public bool Has(string feature, string option) { return options.Contains(feature + "|" + option); }

        /// <summary>Whether the driver has this feature at all (some, like pages per sheet, have options without names).</summary>
        public bool HasFeature(string feature) { return features.Contains(feature); }

        /// <summary>The driver's features whose own name (without prefix) ends in suffix, e.g. HP's "ns0000:PageRotate180".</summary>
        public List<string> FeaturesEndingWith(string suffix)
        {
            var list = new List<string>();
            foreach (string f in features)
            {
                if (f.Substring(f.IndexOf(':') + 1).EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) list.Add(f);
            }
            list.Sort(StringComparer.Ordinal);
            return list;
        }

        /// <summary>The option of a feature whose own name (without prefix) is one of names, or null.</summary>
        public string OptionNamed(string feature, params string[] names)
        {
            string prefix = feature + "|";
            foreach (string fo in options)
            {
                if (!fo.StartsWith(prefix, StringComparison.Ordinal)) continue;
                string option = fo.Substring(prefix.Length);
                string local = option.Substring(option.IndexOf(':') + 1);
                foreach (string n in names)
                {
                    if (string.Equals(local, n, StringComparison.OrdinalIgnoreCase)) return option;
                }
            }
            return null;
        }

        public static PrinterCaps Read(string printer)
        {
            var caps = new PrinterCaps { Printer = printer };
            using (PrintQueue q = Queues.Open(printer))
            using (var ms = q.GetPrintCapabilitiesAsXml())
            {
                var doc = new XmlDocument();
                doc.Load(ms);
                caps.Parse(doc);
            }
            return caps;
        }

        void Parse(XmlDocument doc)
        {
            var ns = new XmlNamespaceManager(doc.NameTable);
            ns.AddNamespace("psf", PsfNs);
            foreach (XmlAttribute a in doc.DocumentElement.Attributes)
            {
                if (a.Prefix == "xmlns") Namespaces[a.LocalName] = a.Value;
            }
            foreach (XmlElement o in doc.SelectNodes("//psf:Feature/psf:Option", ns))
            {
                var f = (XmlElement)o.ParentNode;
                options.Add(f.GetAttribute("name") + "|" + o.GetAttribute("name"));
            }
            foreach (XmlElement f in doc.SelectNodes("//psf:Feature", ns)) features.Add(f.GetAttribute("name"));

            foreach (XmlElement o in doc.SelectNodes("//psf:Feature[@name='psk:PageMediaSize']/psf:Option", ns))
            {
                string name = o.GetAttribute("name");
                if (name == CustomOption) { CustomSupported = true; continue; }
                double w = Scored(o, ns, "psk:MediaSizeWidth"), h = Scored(o, ns, "psk:MediaSizeHeight");
                if (w <= 0 || h <= 0) continue;
                Media.Add(new MediaChoice { Option = name, Display = DisplayName(o, ns) ?? name, WidthMm = w / 1000, HeightMm = h / 1000 });
            }

            XmlElement pw = (XmlElement)doc.SelectSingleNode("//psf:ParameterDef[@name='psk:PageMediaSizeMediaSizeWidth']", ns);
            XmlElement ph = (XmlElement)doc.SelectSingleNode("//psf:ParameterDef[@name='psk:PageMediaSizeMediaSizeHeight']", ns);
            if (CustomSupported && pw != null && ph != null)
            {
                CustomMinW = Prop(pw, ns, "psf:MinValue") / 1000;
                CustomMaxW = Prop(pw, ns, "psf:MaxValue") / 1000;
                CustomMinH = Prop(ph, ns, "psf:MinValue") / 1000;
                CustomMaxH = Prop(ph, ns, "psf:MaxValue") / 1000;
                if (CustomMaxW <= 0 || CustomMaxH <= 0) CustomSupported = false;
            }
            else CustomSupported = false;

            foreach (string feature in new[] { "psk:JobInputBin", "psk:DocumentInputBin", "psk:PageInputBin" })
            {
                XmlNodeList opts = doc.SelectNodes("//psf:Feature[@name='" + feature + "']/psf:Option", ns);
                if (opts.Count == 0) continue;
                foreach (XmlElement o in opts)
                {
                    string name = o.GetAttribute("name");
                    Bins.Add(new BinChoice { Feature = feature, Option = name, Display = DisplayName(o, ns) ?? Pretty(name) });
                }
                break;
            }

            HasLandscape = doc.SelectSingleNode("//psf:Feature[@name='psk:PageOrientation']/psf:Option[@name='psk:Landscape']", ns) != null;
            HasCopies = doc.SelectSingleNode("//psf:ParameterDef[@name='psk:JobCopiesAllDocuments']", ns) != null;
            HasScalingNone = doc.SelectSingleNode("//psf:Feature[@name='psk:PageScaling']/psf:Option[@name='psk:None']", ns) != null;
        }

        static double Scored(XmlElement o, XmlNamespaceManager ns, string prop)
        {
            XmlNode v = o.SelectSingleNode("psf:ScoredProperty[@name='" + prop + "']/psf:Value", ns);
            double d;
            return v != null && double.TryParse(v.InnerText, NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? d : 0;
        }

        static double Prop(XmlElement o, XmlNamespaceManager ns, string prop)
        {
            XmlNode v = o.SelectSingleNode("psf:Property[@name='" + prop + "']/psf:Value", ns);
            double d;
            return v != null && double.TryParse(v.InnerText, NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? d : 0;
        }

        static string DisplayName(XmlElement o, XmlNamespaceManager ns)
        {
            XmlNode v = o.SelectSingleNode("psf:Property[@name='psk:DisplayName']/psf:Value", ns);
            if (v == null) return null;
            string s = v.InnerText.Replace("&", "").Trim();
            return s.Length == 0 ? null : s;
        }

        static string Pretty(string option)
        {
            int c = option.IndexOf(':');
            return c >= 0 ? option.Substring(c + 1) : option;
        }

        static double Ceil01(double v) { return Math.Ceiling(v * 10 - 1e-6) / 10; }

        /// <summary>The tray to suggest: a manual-feed / bypass tray if the printer has one.</summary>
        public BinChoice SuggestBin()
        {
            foreach (var b in Bins)
            {
                string t = (b.Option + " " + b.Display).ToLowerInvariant();
                if (t.Contains("manual") || t.Contains("bypass") || t.Contains("multipurpose") || t.Contains("mp tray")) return b;
            }
            foreach (var b in Bins) if (b.Option == "psk:AutoSelect") return b;
            return Bins.Count > 0 ? Bins[0] : null;
        }

        /// <summary>
        /// The paper size to tell the printer: a custom size as close to the leaf as the driver allows (it may have a
        /// minimum - the HP M281fdw's is 76 mm wide, 127 mm long), else the smallest named size the leaf fits on.
        /// Landscape = the leaf goes in short edge first, so its height runs across the printer.
        /// </summary>
        public MediaChoice SuggestMedia(double leafWidthMm, double leafHeightMm, bool landscape)
        {
            double across = landscape ? leafHeightMm : leafWidthMm, along = landscape ? leafWidthMm : leafHeightMm;
            if (CustomSupported)
            {
                double w = Ceil01(Math.Max(across, CustomMinW)), h = Ceil01(Math.Max(along, CustomMinH));
                if (w <= CustomMaxW + 0.01 && h <= CustomMaxH + 0.01) return CustomChoice(w, h);
            }
            MediaChoice best = null;
            foreach (var m in Media)
            {
                if (m.WidthMm > m.HeightMm) continue;
                if (m.WidthMm + 0.5 < across || m.HeightMm + 0.5 < along) continue;
                if (best == null || m.WidthMm * m.HeightMm < best.WidthMm * best.HeightMm) best = m;
            }
            if (best != null) return best;
            foreach (var m in Media) if (m.Option == "psk:ISOA4") return m;
            return Media.Count > 0 ? Media[0] : null;
        }

        public static MediaChoice CustomChoice(double widthMm, double heightMm)
        {
            return new MediaChoice
            {
                Option = CustomOption,
                WidthMm = widthMm,
                HeightMm = heightMm,
                Display = "Custom " + widthMm.ToString("0.#", CultureInfo.InvariantCulture) + " x " + heightMm.ToString("0.#", CultureInfo.InvariantCulture) + " mm",
            };
        }
    }
}
