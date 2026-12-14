using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Syniq.ChequePrinter
{
    /// <summary>
    /// What the cheque printer does with a cheque, machine-wide: %ProgramData%\Syniq\Cheque Printer\settings.ini.
    /// Written by the setup window; read fresh by the agent for every job, so a change applies to the next cheque.
    /// </summary>
    internal sealed class Settings
    {
        /// <summary>The real printer the cheques go to.</summary>
        public string Printer = "";

        /// <summary>The tray, as the printer's driver names it (feature + option), and how the driver displays it.</summary>
        public string BinFeature = "";
        public string BinOption = "";
        public string BinDisplay = "";

        /// <summary>The bank's cheque leaf, as the cheque is read (wide side first).</summary>
        public double LeafWidthMm = 172;
        public double LeafHeightMm = 74;

        /// <summary>
        /// The paper size the real printer is told to use, as its driver defines the sheet (width = across the feed).
        /// MediaOption "psk:CustomMediaSize" = a custom size of MediaWidthMm x MediaHeightMm; anything else = that named size.
        /// </summary>
        public string MediaOption = "";
        public string MediaDisplay = "";
        public double MediaWidthMm;
        public double MediaHeightMm;

        /// <summary>Landscape = the leaf goes in narrow side first (172 mm along the feed), the usual way.</summary>
        public bool Landscape = true;

        /// <summary>
        /// Where the leaf sits on a sheet longer than it: "leading" (the edge that enters the printer first),
        /// "trailing" or "center". Across the feed: "center" (most trays centre the paper), "start" or "end".
        /// </summary>
        public string AlongAlign = "leading";
        public string AcrossAlign = "center";

        /// <summary>The fine adjustment from the alignment test, in millimetres (+ = right / down on the cheque).</summary>
        public double OffsetRightMm;
        public double OffsetDownMm;

        /// <summary>A cheque job older than this is thrown away instead of printed (the agent was not running).</summary>
        public int MaxJobAgeMinutes = 10;

        /// <summary>
        /// The printer's network address for printing from Syniq through the local helper (2026-12-13): an IP
        /// ("192.168.110.236") or an IPP address ("ipp://host:631/ipp/print"). Empty = the helper cannot print.
        /// </summary>
        public string PrinterAddress = "";

        /// <summary>The port the local helper listens on, on 127.0.0.1 only (Syniq's web app looks for it there).</summary>
        public int HelperPort = LocalHelper.DefaultPort;

        /// <summary>More web origins allowed to print through the helper, comma separated (Syniq's own sites always are).</summary>
        public string AllowedOrigins = "";

        public bool IsCustomMedia { get { return MediaOption == "psk:CustomMediaSize"; } }

        /// <summary>The machine-wide settings folder setup creates (and uninstall deletes): never redirected.</summary>
        public static string MachineDataDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Syniq", "Cheque Printer"); }
        }

        /// <summary>
        /// Where the agent and the settings window read and write settings: the machine folder, unless the test
        /// variable SYNIQ_CHEQUE_PRINTER_DATA points elsewhere (testing without admin rights; setup never sets it and
        /// the elevated install/uninstall steps ignore it).
        /// </summary>
        public static string DataDir
        {
            get
            {
                string over = Environment.GetEnvironmentVariable("SYNIQ_CHEQUE_PRINTER_DATA");
                return string.IsNullOrEmpty(over) ? MachineDataDir : over;
            }
        }

        public static string FilePath { get { return Path.Combine(DataDir, "settings.ini"); } }

        static string F(double v) { return v.ToString("0.###", CultureInfo.InvariantCulture); }

        public string Serialize()
        {
            var sb = new StringBuilder();
            sb.AppendLine("; Syniq Cheque Printer settings - change them from the Syniq Cheque Printer settings window.");
            Add(sb, "Printer", Printer);
            Add(sb, "BinFeature", BinFeature);
            Add(sb, "BinOption", BinOption);
            Add(sb, "BinDisplay", BinDisplay);
            Add(sb, "LeafWidthMm", F(LeafWidthMm));
            Add(sb, "LeafHeightMm", F(LeafHeightMm));
            Add(sb, "MediaOption", MediaOption);
            Add(sb, "MediaDisplay", MediaDisplay);
            Add(sb, "MediaWidthMm", F(MediaWidthMm));
            Add(sb, "MediaHeightMm", F(MediaHeightMm));
            Add(sb, "Landscape", Landscape ? "1" : "0");
            Add(sb, "AlongAlign", AlongAlign);
            Add(sb, "AcrossAlign", AcrossAlign);
            Add(sb, "OffsetRightMm", F(OffsetRightMm));
            Add(sb, "OffsetDownMm", F(OffsetDownMm));
            Add(sb, "MaxJobAgeMinutes", MaxJobAgeMinutes.ToString(CultureInfo.InvariantCulture));
            Add(sb, "PrinterAddress", PrinterAddress);
            Add(sb, "HelperPort", HelperPort.ToString(CultureInfo.InvariantCulture));
            Add(sb, "AllowedOrigins", AllowedOrigins);
            return sb.ToString();
        }

        static void Add(StringBuilder sb, string key, string value)
        {
            sb.Append(key).Append('=').Append((value ?? "").Replace("\r", " ").Replace("\n", " ")).AppendLine();
        }

        public static Settings Parse(string text)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == ';' || line[0] == '#') continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                map[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
            }
            var s = new Settings();
            s.Printer = Str(map, "Printer", s.Printer);
            s.BinFeature = Str(map, "BinFeature", s.BinFeature);
            s.BinOption = Str(map, "BinOption", s.BinOption);
            s.BinDisplay = Str(map, "BinDisplay", s.BinDisplay);
            s.LeafWidthMm = Num(map, "LeafWidthMm", s.LeafWidthMm);
            s.LeafHeightMm = Num(map, "LeafHeightMm", s.LeafHeightMm);
            s.MediaOption = Str(map, "MediaOption", s.MediaOption);
            s.MediaDisplay = Str(map, "MediaDisplay", s.MediaDisplay);
            s.MediaWidthMm = Num(map, "MediaWidthMm", s.MediaWidthMm);
            s.MediaHeightMm = Num(map, "MediaHeightMm", s.MediaHeightMm);
            s.Landscape = Str(map, "Landscape", "1") != "0";
            s.AlongAlign = Str(map, "AlongAlign", s.AlongAlign);
            s.AcrossAlign = Str(map, "AcrossAlign", s.AcrossAlign);
            s.OffsetRightMm = Num(map, "OffsetRightMm", s.OffsetRightMm);
            s.OffsetDownMm = Num(map, "OffsetDownMm", s.OffsetDownMm);
            s.MaxJobAgeMinutes = (int)Num(map, "MaxJobAgeMinutes", s.MaxJobAgeMinutes);
            s.PrinterAddress = Str(map, "PrinterAddress", s.PrinterAddress);
            int port = (int)Num(map, "HelperPort", s.HelperPort);
            s.HelperPort = port > 1024 && port < 65536 ? port : LocalHelper.DefaultPort;
            s.AllowedOrigins = Str(map, "AllowedOrigins", s.AllowedOrigins);
            return s;
        }

        static string Str(Dictionary<string, string> m, string k, string d)
        {
            string v;
            return m.TryGetValue(k, out v) ? v : d;
        }

        static double Num(Dictionary<string, string> m, string k, double d)
        {
            string v;
            double r;
            return m.TryGetValue(k, out v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out r) ? r : d;
        }

        public static Settings Load() { return LoadFrom(DataDir); }

        public static Settings LoadFrom(string dir)
        {
            string file = Path.Combine(dir, "settings.ini");
            for (int attempt = 1; ; attempt++)
            {
                try { return Parse(File.ReadAllText(file, Encoding.UTF8)); }
                catch (FileNotFoundException) { return null; }
                catch (DirectoryNotFoundException) { return null; }
                // Being replaced or written over this very moment (a sharing violation): read it again, never take the
                // moment for "no settings" - the cheque printer would refuse a cheque for that.
                catch (IOException) { if (attempt >= 25) return null; }
                catch (UnauthorizedAccessException) { return null; }
                System.Threading.Thread.Sleep(20);
            }
        }

        public void Save() { SaveIn(DataDir); }

        public void SaveIn(string dir)
        {
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, "settings.ini"), text = Serialize();
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    File.WriteAllText(file, text, new UTF8Encoding(false));
                    return;
                }
                catch (IOException ex)
                {
                    // Being read this very moment (the cheque printer reads it for each cheque): write it in a moment.
                    const int ERROR_SHARING_VIOLATION = 32, ERROR_LOCK_VIOLATION = 33;
                    int code = ex.HResult & 0xFFFF;
                    if (attempt >= 25 || (code != ERROR_SHARING_VIOLATION && code != ERROR_LOCK_VIOLATION)) throw;
                }
                System.Threading.Thread.Sleep(20);
            }
        }

        public Settings Clone() { return Parse(Serialize()); }

        public string ToBase64() { return Convert.ToBase64String(Encoding.UTF8.GetBytes(Serialize())); }

        public static Settings FromBase64(string b64) { return Parse(Encoding.UTF8.GetString(Convert.FromBase64String(b64))); }
    }
}
