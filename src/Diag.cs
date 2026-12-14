using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Printing;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Xml;

namespace Syniq.ChequePrinter
{
    /// <summary>
    /// Console diagnostics for the cheque printer (a separate exe, SyniqChequePrinterDiag.exe). Printing commands
    /// refuse any queue whose port is not "nul:" unless --real is given, so tests never reach paper by accident.
    /// </summary>
    internal static class Diag
    {
        [STAThread]
        static int Main(string[] args)
        {
            try { return Run(args); }
            catch (Exception ex)
            {
                Console.Error.WriteLine("ERROR: " + ex);
                return 2;
            }
        }

        static bool real;

        static int Run(string[] argv)
        {
            var args = new List<string>();
            foreach (string a in argv)
            {
                if (a == "--real") real = true;
                else args.Add(a);
            }
            if (args.Count == 0) { Usage(); return 1; }
            switch (args[0].ToLowerInvariant())
            {
                case "caps": Caps(args[1]); return 0;
                case "settings": Console.Write(Suggested(args[1]).Serialize()); return 0;
                case "ticket": Ticket(args[1]); return 0;
                case "rewrite": Rewrite(args[1], args[2], args[3]); return 0;
                case "print": Print(args[1], args[2]); return 0;
                case "testpattern": TestPatternCmd(args[1], args.Count > 2 ? args[2] : null); return 0;
                case "sheettest":
                {
                    // The helper's alignment test as a PDF file (nothing printed): sheettest <out.pdf> [address]
                    Settings s = Settings.Load() ?? new Settings();
                    if (args.Count > 2) s.PrinterAddress = args[2];
                    File.WriteAllBytes(args[1], PdfSheet.AlignmentTest(s));
                    Console.WriteLine("written " + args[1] + "  (rotate " + PdfSheet.RotateOf(s) + ", offset " + s.OffsetRightMm + "/" + s.OffsetDownMm + " mm)");
                    return 0;
                }
                case "jobs": Jobs(args[1]); return 0;
                case "readjob": File.WriteAllBytes(args[3], Spooler.ReadJob(args[1], uint.Parse(args[2]))); Console.WriteLine("written " + args[3]); return 0;
                case "deletejob": Spooler.DeleteJob(args[1], uint.Parse(args[2])); Console.WriteLine("deleted"); return 0;
                case "jobinfo": JobInfo(args[1], uint.Parse(args[2])); return 0;
                case "probe": Console.WriteLine("probe job " + args[2] + ": " + Spooler.ProbeJob(args[1], uint.Parse(args[2])) + " (0 = readable)"); return 0;
                case "xpsinfo": XpsInfo(File.ReadAllBytes(args[1])); return 0;
                case "pause": Spooler.Pause(args[1]); Console.WriteLine("paused: " + Spooler.IsPaused(args[1])); return 0;
                case "resume": Guard(args[1]); Spooler.Resume(args[1]); Console.WriteLine("paused: " + Spooler.IsPaused(args[1])); return 0;
                case "state":
                    Console.WriteLine("installed: " + Program.IsInstalled + "   any part present: " + Installer.AnyPartPresent()
                        + "   agent running: " + Program.AgentRunning() + "   session user: " + Program.RunningAsSessionUser());
                    Console.WriteLine("machine problem: " + (Installer.MachineProblem() ?? "(none)"));
                    {
                        double[] form = Spooler.FormSizeMm(Program.FormName);
                        Settings cur = Settings.Load();
                        Console.WriteLine("form \"" + Program.FormName + "\": " + (form == null ? "missing" : form[0].ToString(CultureInfo.InvariantCulture) + " x " + form[1].ToString(CultureInfo.InvariantCulture) + " mm")
                            + "   settings leaf: " + (cur == null ? "(no settings)" : cur.LeafWidthMm.ToString(CultureInfo.InvariantCulture) + " x " + cur.LeafHeightMm.ToString(CultureInfo.InvariantCulture) + " mm")
                            + "   form matches leaf: " + (cur == null ? "-" : Installer.FormMatches(cur).ToString()));
                    }
                    return 0;
                case "acl-test": AclTest(args[1]); return 0;
                case "replace-test": ReplaceTest(args[1]); return 0;
                case "buildtime":
                    for (int i = 1; i < args.Count; i++)
                    {
                        DateTime? t = Program.BuildTimeUtc(args[i]);
                        Console.WriteLine((t.HasValue ? t.Value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " UTC" : "(cannot read)") + "  " + args[i]);
                    }
                    if (args.Count == 3)
                    {
                        DateTime? a = Program.BuildTimeUtc(args[1]), b = Program.BuildTimeUtc(args[2]);
                        Console.WriteLine(!a.HasValue || !b.HasValue ? "cannot compare" : a.Value > b.Value ? "first is NEWER" : a.Value < b.Value ? "first is OLDER" : "same build time");
                    }
                    return 0;
                case "remove-later-test": Installer.RemoveLater(args[1], args[2], int.Parse(args[3], CultureInfo.InvariantCulture)); Console.WriteLine("started"); return 0;
                case "attrs":
                    {
                        // attrs <queue> [set-hex [clear-hex [port]]]: shows (and changes) the queue's attribute bits and port.
                        if (args.Count > 2)
                        {
                            Guard(args[1]);
                            uint set = uint.Parse(args[2], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                            uint clear = args.Count > 3 ? uint.Parse(args[3], NumberStyles.HexNumber, CultureInfo.InvariantCulture) : 0;
                            Spooler.SetAttributesAndPort(args[1], set, clear, args.Count > 4 ? args[4] : null);
                        }
                        QueueInfo qi = Spooler.Info(args[1]);
                        Console.WriteLine("attributes 0x" + qi.Attributes.ToString("X") + "  keep printed: " + qi.KeepsPrintedJobs + "  spool first: " + qi.SpoolsFirst
                            + "  paused: " + qi.Paused + "  port: " + qi.Port + "  driver: " + qi.Driver);
                        return 0;
                    }
                case "addqueue": Spooler.AddQueue(args[1], args[2], args[3], "test"); Spooler.Pause(args[1]); Console.WriteLine("added + paused"); return 0;
                case "deletequeue": Guard(args[1]); Spooler.DeleteQueue(args[1]); Console.WriteLine("deleted"); return 0;
                case "deleteform":
                    // Only the cheque printer's own form and test forms: never a form someone else made (e.g. "cheque").
                    if (args[1] != Program.FormName && !args[1].StartsWith("zz-", StringComparison.Ordinal))
                    {
                        Console.WriteLine("refused: only \"" + Program.FormName + "\" or zz-... test forms");
                        return 1;
                    }
                    Console.WriteLine(Spooler.RemoveForm(args[1]) ? "form deleted" : "form not deleted (missing or in use)");
                    return 0;
                case "setup-queue":
                    {
                        Settings s = args.Count > 1 ? Suggested(args[1]) : new Settings();
                        Installer.SetupQueue(s);
                        Console.WriteLine("queue ready; paused=" + Spooler.IsPaused(Program.QueueName) + "; port=" + Spooler.PortOf(Program.QueueName));
                        return 0;
                    }
                case "queue-ticket":
                    using (PrintQueue q = Queues.Open(args[1])) Console.WriteLine(Tickets.Xml(q.DefaultPrintTicket));
                    return 0;
                case "render": Render(args[1], args[2], args.Count > 3 ? double.Parse(args[3], CultureInfo.InvariantCulture) : 200); return 0;
                case "ui-snapshot": UiSnapshot(args[1]); return 0;
                default: Usage(); return 1;
            }
        }

        static void Usage()
        {
            Console.WriteLine("caps|settings|ticket <printer>; rewrite <spool> <printer> <out.xps>; print <spool> <printer>; testpattern <printer> [out.xps];");
            Console.WriteLine("jobs <queue>; readjob <queue> <id> <out>; deletejob <queue> <id>; jobinfo <queue> <id>; xpsinfo <file>;");
            Console.WriteLine("pause <queue>; addqueue <queue> <driver> <port>; deletequeue <queue>; setup-queue [printer]; queue-ticket <queue>   [--real]");
        }

        /// <summary>The settings the setup window would suggest for this printer (or the saved ones, if they are for it).</summary>
        static Settings Suggested(string printer)
        {
            Settings saved = Settings.Load();
            if (saved != null && string.Equals(saved.Printer, printer, StringComparison.OrdinalIgnoreCase)) return saved;
            var s = new Settings { Printer = printer };
            PrinterCaps caps = PrinterCaps.Read(printer);
            BinChoice b = caps.SuggestBin();
            if (b != null) { s.BinFeature = b.Feature; s.BinOption = b.Option; s.BinDisplay = b.Display; }
            MediaChoice m = caps.SuggestMedia(s.LeafWidthMm, s.LeafHeightMm, s.Landscape);
            if (m != null) { s.MediaOption = m.Option; s.MediaDisplay = m.Display; s.MediaWidthMm = m.WidthMm; s.MediaHeightMm = m.HeightMm; }
            return s;
        }

        /// <summary>
        /// The settings folder's permissions, tried as this (not elevated) account: a test folder gets setup's
        /// permissions, then each thing a user should or should not be able to do is attempted.
        /// </summary>
        static void AclTest(string dir)
        {
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, "settings.ini");
            File.WriteAllText(file, "; before" + Environment.NewLine);
            Installer.PrepareDataDir(dir, false); // the owner stays this account here: setting it to Administrators needs admin rights
            Installer.AllowUsersToChange(file);
            Attempt("rewrite settings.ini (should work)", delegate { new Settings { Printer = "acl test" }.SaveIn(dir); });
            Attempt("read it back (should work)", delegate { Console.WriteLine("      printer = " + Settings.Parse(File.ReadAllText(file)).Printer); });
            Attempt("delete settings.ini (should fail)", delegate { File.Delete(file); });
            Attempt("rename settings.ini (should fail)", delegate { File.Move(file, file + ".x"); });
            Attempt("add another file (should fail)", delegate { File.WriteAllText(Path.Combine(dir, "planted.txt"), "x"); });
            Attempt("add a folder (should fail)", delegate { Directory.CreateDirectory(Path.Combine(dir, "sub")); });
        }

        /// <summary>
        /// Replaces settings.ini many times (as the elevated step does) while another thread keeps reading it the way the
        /// cheque printer does: every read must find a whole file. Then once while a reader holds it open for 0.5 s.
        /// </summary>
        static void ReplaceTest(string dir)
        {
            Directory.CreateDirectory(dir);
            var a = new Settings { Printer = "replace test A" };
            var b = new Settings { Printer = "replace test B", LeafWidthMm = 160 };
            Installer.SaveMachineSettings(a, dir);
            int reads = 0, none = 0, other = 0;
            string path = Path.Combine(dir, "settings.ini");
            var raw = new Dictionary<string, int>();
            using (var stop = new ManualResetEvent(false))
            {
                var reader = new Thread(delegate()
                {
                    while (!stop.WaitOne(0))
                    {
                        Settings r = Settings.LoadFrom(dir);
                        reads++;
                        if (r == null) none++;
                        else if (r.Printer != a.Printer && r.Printer != b.Printer) other++;
                        // The same read done plainly, once, to see what a single attempt can meet.
                        string what;
                        try { what = File.Exists(path) ? (File.ReadAllText(path).Length > 0 ? null : "empty file") : "File.Exists false"; }
                        catch (Exception ex) { what = ex.GetType().Name + " 0x" + Marshal.GetHRForException(ex).ToString("X8"); }
                        if (what != null) { int n; raw.TryGetValue(what, out n); raw[what] = n + 1; }
                    }
                });
                reader.Start();
                var sw = Stopwatch.StartNew();
                string failed = null;
                try
                {
                    // As the elevated step replaces it, then as a user's Save rewrites it in place.
                    for (int i = 0; i < 200; i++) Installer.SaveMachineSettings(i % 2 == 0 ? b : a, dir);
                    for (int i = 0; i < 200; i++) (i % 2 == 0 ? a : b).SaveIn(dir);
                }
                catch (Exception ex) { failed = ex.GetType().Name + ": " + ex.Message; }
                finally
                {
                    stop.Set();
                    reader.Join();
                }
                sw.Stop();
                Console.WriteLine("200 replacements + 200 rewrites in " + sw.ElapsedMilliseconds + " ms while reading: " + reads + " reads, " + none + " found no settings, " + other + " found other text");
                if (failed != null) Console.WriteLine("      A WRITE FAILED: " + failed);
                foreach (var kv in raw) Console.WriteLine("      a single plain read met: " + kv.Key + " x" + kv.Value);
            }
            string file = Path.Combine(dir, "settings.ini");
            var held = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            var closer = new Thread(delegate() { Thread.Sleep(500); held.Dispose(); });
            closer.Start();
            var wait = Stopwatch.StartNew();
            Attempt("replace while a reader holds it (should wait, then work)", delegate { Installer.SaveMachineSettings(b, dir); });
            Console.WriteLine("      waited " + wait.ElapsedMilliseconds + " ms; printer now = " + Settings.LoadFrom(dir).Printer);
            closer.Join();
            var names = new List<string>();
            foreach (string f in Directory.GetFiles(dir)) names.Add(Path.GetFileName(f));
            Console.WriteLine("files left: " + string.Join(", ", names.ToArray()));
            bool usersMayWrite = false;
            foreach (FileSystemAccessRule r in File.GetAccessControl(file).GetAccessRules(true, false, typeof(SecurityIdentifier)))
                if (r.IdentityReference.Value == "S-1-5-32-545" && (r.FileSystemRights & FileSystemRights.WriteData) != 0 && r.AccessControlType == AccessControlType.Allow) usersMayWrite = true;
            Console.WriteLine("Users may rewrite it: " + usersMayWrite);
        }

        static void Attempt(string what, Action a)
        {
            try { a(); Console.WriteLine("  " + what + ": DONE"); }
            catch (Exception ex) { Console.WriteLine("  " + what + ": refused (" + ex.GetType().Name + ")"); }
        }

        static void Guard(string printer)
        {
            string port = Spooler.PortOf(printer);
            if (!real && !string.Equals(port, "nul:", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Refusing to print to \"" + printer + "\" (port " + port + "): it may reach paper. Use --real only on the user's word.");
        }

        static void Caps(string printer)
        {
            PrinterCaps c = PrinterCaps.Read(printer);
            Console.WriteLine("driver: " + Spooler.DriverOf(printer) + "   port: " + Spooler.PortOf(printer));
            Console.WriteLine("custom size: " + (c.CustomSupported
                ? string.Format(CultureInfo.InvariantCulture, "yes, width {0}-{1} mm, height {2}-{3} mm", c.CustomMinW, c.CustomMaxW, c.CustomMinH, c.CustomMaxH) : "no"));
            Console.WriteLine("landscape: " + c.HasLandscape + "   copies: " + c.HasCopies + "   scaling none: " + c.HasScalingNone);
            Console.WriteLine("bins:");
            foreach (BinChoice b in c.Bins) Console.WriteLine("  " + b.Feature + " / " + b.Option + "  \"" + b.Display + "\"");
            Console.WriteLine("named sizes: " + c.Media.Count);
            foreach (MediaChoice m in c.Media)
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "  {0,-45} {1,7:0.0} x {2,7:0.0}  {3}", m.Option, m.WidthMm, m.HeightMm, m.Display));
            BinChoice sb = c.SuggestBin();
            MediaChoice sm = c.SuggestMedia(172, 74, true);
            Console.WriteLine("suggested bin: " + (sb == null ? "-" : sb.Display) + "   suggested paper: " + (sm == null ? "-" : sm.Display + " (" + sm.Option + ")"));
            Console.WriteLine("namespaces: " + string.Join(", ", new List<string>(c.Namespaces.Keys).ToArray()));
        }

        static void Ticket(string printer)
        {
            Settings s = Suggested(printer);
            PrinterCaps caps = PrinterCaps.Read(printer);
            Console.WriteLine("---- delta");
            Console.WriteLine(Tickets.BuildDelta(caps, s));
            using (PrintQueue q = Queues.Open(printer))
            {
                PrintTicket t = Tickets.Validated(q, caps, s);
                string xml = Tickets.Xml(t);
                Console.WriteLine("---- validated");
                Console.WriteLine(xml);
                Console.WriteLine("---- validated, in short");
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(xml,
                    "<psf:Feature name=\"(psk:[A-Za-z]+)\">\\s*<psf:Option(?: name=\"([^\"]+)\")?[^>]*>(?:\\s*<psf:ScoredProperty name=\"psk:(PagesPerSheet|SheetsPerPage)\">\\s*<psf:Value[^>]*>(\\d+))?"))
                    Console.WriteLine("  " + m.Groups[1].Value + " = " + (m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value + " " + m.Groups[4].Value));
                Console.WriteLine("---- check: " + (Tickets.Check(t, caps, s) ?? "kept everything"));
                // The same ticket as if the driver (or its Printing Defaults) had changed it: Check must refuse each.
                string bad = xml.Replace("name=\"psk:OneSided\"", "name=\"psk:TwoSidedLongEdge\"");
                bad = System.Text.RegularExpressions.Regex.Replace(bad, "(name=\"psk:PagesPerSheet\">\\s*<psf:Value[^>]*>)1<", "${1}2<");
                NegativeCheck("two-sided and 2-up", bad, caps, s);
                string turned = System.Text.RegularExpressions.Regex.Replace(xml,
                    "(<psf:Feature name=\"[^\"]*Rotate180\">\\s*<psf:Option name=\"[^\":]*:)(NoRotation|False)\"",
                    m => m.Groups[1].Value + (m.Groups[2].Value == "False" ? "True" : "Rotate180") + "\"");
                if (turned != xml) NegativeCheck("turned 180 degrees", turned, caps, s);
                else Console.WriteLine("---- (no rotate-180 feature in this ticket)");
                string marked = System.Text.RegularExpressions.Regex.IsMatch(xml, "<psf:Feature name=\"psk:PageWatermark\">")
                    ? System.Text.RegularExpressions.Regex.Replace(xml, "(<psf:Feature name=\"psk:PageWatermark\">\\s*<psf:Option name=\")[^\"]*\"", "${1}psk:Text\"")
                    : xml.Replace("</psf:PrintTicket>", "<psf:Feature name=\"psk:PageWatermark\"><psf:Option name=\"psk:Text\"/></psf:Feature></psf:PrintTicket>");
                NegativeCheck("with a text watermark", marked, caps, s);
                NegativeCheck("upside-down landscape", xml.Replace("name=\"psk:Landscape\"", "name=\"psk:ReverseLandscape\""), caps, s);
                Console.WriteLine("---- layout: " + Layout.For(t, s).Describe());
            }
        }

        static void NegativeCheck(string what, string ticketXml, PrinterCaps caps, Settings s)
        {
            PrintTicket t;
            using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(ticketXml))) t = new PrintTicket(ms);
            string fix;
            string changed = Tickets.Check(t, caps, s, out fix);
            Console.WriteLine("---- check of that ticket " + what + " (must refuse): " + (changed == null ? "kept everything - WRONG" : changed + "  ->  " + fix));
        }

        static void Rewrite(string spool, string printer, string output)
        {
            Settings s = Suggested(printer);
            PrinterCaps caps = PrinterCaps.Read(printer);
            using (PrintQueue q = Queues.Open(printer))
            {
                PrintTicket t = Tickets.Validated(q, caps, s);
                Layout l = Layout.For(t, s);
                XpsLeaf.Result r = XpsLeaf.Rewrite(File.ReadAllBytes(spool), l);
                if (r.Problem != null) { Console.WriteLine("PROBLEM: " + r.Problem); return; }
                File.WriteAllBytes(output, r.Package);
                Console.WriteLine("layout: " + l.Describe());
                foreach (string n in r.Notes) Console.WriteLine("note: " + n);
                Console.WriteLine("pages: " + r.Pages + "  written " + output);
            }
        }

        static void Print(string spool, string printer)
        {
            Guard(printer);
            Settings s = Suggested(printer);
            Console.WriteLine(ChequeJob.Print(File.ReadAllBytes(spool), s, "Syniq cheque (diag)"));
        }

        static void TestPatternCmd(string printer, string output)
        {
            Settings s = Suggested(printer);
            byte[] leaf = TestPattern.Build(s);
            if (output != null) { File.WriteAllBytes(output, leaf); Console.WriteLine("written " + output + " (" + leaf.Length + " bytes)"); return; }
            Guard(printer);
            Console.WriteLine(ChequeJob.Print(leaf, s, "Syniq cheque alignment test (diag)"));
        }

        static void Jobs(string queue)
        {
            Console.WriteLine("paused: " + Spooler.IsPaused(queue) + "   port: " + Spooler.PortOf(queue));
            foreach (SpoolJob j in Spooler.GetJobs(queue))
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "  job {0}  owner {1}  status 0x{2:X}  pages {3}  submitted {4:HH:mm:ss}  key {6}  \"{5}\"",
                    j.Id, j.Owner, j.Status, j.TotalPages, j.SubmittedUtc.ToLocalTime(), j.Document, j.Key));
        }

        // ------------------------------------------------------------------ the job's DEVMODE (GDI-driver queues)

        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "OpenPrinterW")]
        static extern bool OpenPrinter(string name, out IntPtr handle, IntPtr defaults);
        [DllImport("winspool.drv", SetLastError = true)]
        static extern bool ClosePrinter(IntPtr handle);
        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetJobW")]
        static extern bool GetJob(IntPtr handle, uint jobId, uint level, IntPtr buffer, uint cbBuf, out uint needed);

        static void JobInfo(string queue, uint jobId)
        {
            IntPtr h;
            if (!OpenPrinter(queue, out h, IntPtr.Zero)) throw new System.ComponentModel.Win32Exception();
            try
            {
                uint needed;
                GetJob(h, jobId, 2, IntPtr.Zero, 0, out needed);
                IntPtr buf = Marshal.AllocHGlobal((int)needed);
                try
                {
                    if (!GetJob(h, jobId, 2, buf, needed, out needed)) throw new System.ComponentModel.Win32Exception();
                    int p = IntPtr.Size;
                    // JOB_INFO_2: JobId, then 9 string pointers, then pDevMode.
                    IntPtr pDatatype = Marshal.ReadIntPtr(buf, p * 6);
                    IntPtr pDriver = Marshal.ReadIntPtr(buf, p * 9);
                    IntPtr dm = Marshal.ReadIntPtr(buf, p * 10);
                    Console.WriteLine("datatype: " + Marshal.PtrToStringUni(pDatatype) + "   driver: " + Marshal.PtrToStringUni(pDriver));
                    if (dm == IntPtr.Zero) { Console.WriteLine("no DEVMODE"); return; }
                    Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                        "DEVMODE fields 0x{0:X}: orientation {1}  paperSize {2}  length {3} (0.1 mm)  width {4} (0.1 mm)  scale {5}  copies {6}  source {7}  form \"{8}\"  duplex {9} (1 = one-sided)",
                        Marshal.ReadInt32(dm, 72), Marshal.ReadInt16(dm, 76), Marshal.ReadInt16(dm, 78), Marshal.ReadInt16(dm, 80), Marshal.ReadInt16(dm, 82),
                        Marshal.ReadInt16(dm, 84), Marshal.ReadInt16(dm, 86), Marshal.ReadInt16(dm, 88), Marshal.PtrToStringUni(new IntPtr(dm.ToInt64() + 102), 32).TrimEnd('\0'),
                        Marshal.ReadInt16(dm, 94)));
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            finally { ClosePrinter(h); }
        }

        // ------------------------------------------------------------------ pictures, for checking by eye

        /// <summary>Renders page 1 of an XPS file (MS XPS markup) to a PNG, with a thin grey sheet border.</summary>
        static void Render(string xps, string png, double dpi)
        {
            string tmp = Path.Combine(Path.GetTempPath(), "syniq-render-" + Guid.NewGuid().ToString("N") + ".xps");
            File.Copy(xps, tmp);
            try
            {
                using (var doc = new System.Windows.Xps.Packaging.XpsDocument(tmp, FileAccess.Read))
                {
                    var fds = doc.GetFixedDocumentSequence();
                    System.Windows.Documents.DocumentPage page = fds.DocumentPaginator.GetPage(0);
                    double w = page.Size.Width, h = page.Size.Height;
                    var dv = new System.Windows.Media.DrawingVisual();
                    using (var dc = dv.RenderOpen())
                    {
                        dc.DrawRectangle(System.Windows.Media.Brushes.White, new System.Windows.Media.Pen(System.Windows.Media.Brushes.Gray, 1), new System.Windows.Rect(0, 0, w, h));
                        dc.DrawRectangle(new System.Windows.Media.VisualBrush(page.Visual), null, new System.Windows.Rect(0, 0, w, h));
                    }
                    var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(w * dpi / 96), (int)Math.Ceiling(h * dpi / 96), dpi, dpi, System.Windows.Media.PixelFormats.Pbgra32);
                    bmp.Render(dv);
                    var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                    using (var fs = File.Create(png)) enc.Save(fs);
                    Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "page {0:0.0} x {1:0.0} mm -> {2}", Layout.ToMm(w), Layout.ToMm(h), png));
                }
            }
            finally { try { File.Delete(tmp); } catch (IOException) { } }
        }

        /// <summary>Draws the setup window off-screen into a PNG (no window appears on the desktop).</summary>
        static void UiSnapshot(string png)
        {
            System.Windows.Forms.Application.EnableVisualStyles();
            using (var f = new SetupForm())
            {
                f.StartPosition = System.Windows.Forms.FormStartPosition.Manual;
                f.Location = new System.Drawing.Point(-20000, -20000);
                f.ShowInTaskbar = false;
                f.Show();
                for (int i = 0; i < 20; i++) { System.Windows.Forms.Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                using (var bmp = new System.Drawing.Bitmap(f.Width, f.Height))
                {
                    f.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, f.Width, f.Height));
                    bmp.Save(png, System.Drawing.Imaging.ImageFormat.Png);
                }
                Console.WriteLine("window " + f.Width + " x " + f.Height + " px -> " + png);
                Console.WriteLine("closing it untouched would ask to save: " + f.WouldAskToSave);
                // Disposed without Close(): a "Save the changes?" box here would hang the diagnostics off-screen.
            }
        }

        // ------------------------------------------------------------------ what is inside an XPS package

        static void XpsInfo(byte[] package)
        {
            using (var zip = new ZipArchive(new MemoryStream(package), ZipArchiveMode.Read))
            {
                foreach (ZipArchiveEntry e in zip.Entries)
                {
                    Console.WriteLine(string.Format("  {0,8}  {1}", e.Length, e.FullName));
                    string lower = e.FullName.ToLowerInvariant();
                    string text;
                    using (var sr = new StreamReader(e.Open(), Encoding.UTF8, true)) text = sr.ReadToEnd();
                    if (lower.EndsWith(".fpage", StringComparison.Ordinal) || lower.Contains(".fpage/"))
                    {
                        try
                        {
                            var doc = new XmlDocument();
                            doc.LoadXml(text);
                            XmlElement root = doc.DocumentElement;
                            Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "      FixedPage {0} x {1}  ({2:0.0} x {3:0.0} mm)  ns {4}",
                                root.GetAttribute("Width"), root.GetAttribute("Height"),
                                Layout.ToMm(double.Parse(root.GetAttribute("Width"), CultureInfo.InvariantCulture)),
                                Layout.ToMm(double.Parse(root.GetAttribute("Height"), CultureInfo.InvariantCulture)), root.NamespaceURI));
                            int shown = 0;
                            foreach (XmlNode n in root.ChildNodes)
                            {
                                var el = n as XmlElement;
                                if (el == null) continue;
                                Console.WriteLine("      <" + el.LocalName + " RenderTransform=\"" + el.GetAttribute("RenderTransform") + "\" Clip=\"" + el.GetAttribute("Clip") + "\"> children " + el.ChildNodes.Count);
                                if (++shown >= 4) break;
                            }
                        }
                        catch (XmlException ex) { Console.WriteLine("      (cannot parse: " + ex.Message + ")"); }
                    }
                    else if (text.Contains("PrintTicket") && text.Contains("printschemaframework"))
                    {
                        foreach (string f in new[] { "psk:PageMediaSize", "psk:PageOrientation", "psk:JobInputBin", "psk:DocumentInputBin", "psk:PageInputBin", "psk:PageScaling" })
                        {
                            int i = text.IndexOf("name=\"" + f + "\"", StringComparison.Ordinal);
                            if (i < 0) continue;
                            int o = text.IndexOf("<psf:Option", i, StringComparison.Ordinal);
                            int end = o < 0 ? -1 : text.IndexOf('>', o);
                            if (o > 0 && end > o) Console.WriteLine("      " + f + " -> " + text.Substring(o, end - o + 1));
                        }
                        foreach (string pi in new[] { "psk:PageMediaSizeMediaSizeWidth", "psk:PageMediaSizeMediaSizeHeight" })
                        {
                            int i = text.IndexOf("ParameterInit name=\"" + pi + "\"", StringComparison.Ordinal);
                            if (i < 0) continue;
                            int v = text.IndexOf("<psf:Value", i, StringComparison.Ordinal);
                            int ve = v < 0 ? -1 : text.IndexOf("</psf:Value>", v, StringComparison.Ordinal);
                            if (v > 0 && ve > v) Console.WriteLine("      " + pi + " = " + text.Substring(v, ve - v).Substring(text.Substring(v, ve - v).IndexOf('>') + 1));
                        }
                    }
                }
            }
        }
    }
}
