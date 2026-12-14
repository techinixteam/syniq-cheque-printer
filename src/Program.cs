using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Syniq.ChequePrinter
{
    internal static class Program
    {
        public const string AppName = "Syniq Cheque Printer";
        public const string QueueName = "Syniq Cheque Printer";
        public const string FormName = "Syniq cheque";
        public const string Driver = "Microsoft XPS Document Writer v4";
        /// <summary>
        /// Stand-in driver for the cheque queue where Windows no longer has the XPS Document Writer at all: Windows 11
        /// build 26300 (seen 2026-12-13) reports the XPS feature installed yet ships no prnms001.inf, so turning the
        /// feature on cannot bring it back. Print To PDF is a v4 driver too - the queue still spools the job as XPS,
        /// which is all the agent reads (the queue is paused on "nul:", so the driver itself never runs) - and it
        /// lists the Windows forms, so the "Syniq cheque" paper size appears on it.
        /// </summary>
        public const string FallbackDriver = "Microsoft Print To PDF";

        /// <summary>Whether a queue's driver is one the cheque queue may have (either of the two above).</summary>
        public static bool IsChequeDriver(string driver)
        {
            return string.Equals(driver, Driver, StringComparison.OrdinalIgnoreCase) || string.Equals(driver, FallbackDriver, StringComparison.OrdinalIgnoreCase);
        }
        public const string Port = "nul:";
        public const string ExeName = "SyniqChequePrinter.exe";
        public const string Version = "1.2.0";
        const int ERROR_CANCELLED = 1223;

        public static string InstallDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Syniq", "Cheque Printer"); }
        }

        public static string InstalledExe { get { return Path.Combine(InstallDir, ExeName); } }

        public static string SelfPath { get { return typeof(Program).Assembly.Location; } }

        public static bool RunningInstalledCopy
        {
            get { return string.Equals(Path.GetFullPath(SelfPath), Path.GetFullPath(InstalledExe), StringComparison.OrdinalIgnoreCase); }
        }

        /// <summary>
        /// When an exe was built: the link time csc writes into its PE header (the version number is the same in every
        /// build). Null when it cannot be read.
        /// </summary>
        public static DateTime? BuildTimeUtc(string exe)
        {
            try
            {
                using (var f = new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var r = new BinaryReader(f))
                {
                    if (f.Length < 0x40 || r.ReadUInt16() != 0x5A4D) return null; // "MZ"
                    f.Position = 0x3C;
                    int pe = r.ReadInt32();
                    if (pe <= 0 || pe > f.Length - 12) return null;
                    f.Position = pe;
                    if (r.ReadUInt32() != 0x00004550) return null; // "PE\0\0"
                    f.Position = pe + 8; // COFF header: machine (2 bytes), number of sections (2), then the time stamp
                    return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(r.ReadUInt32());
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        /// <summary>Greater than 0 when this copy was built after the installed one, less than 0 before it, 0 when the same or unknown.</summary>
        public static int CompareWithInstalled()
        {
            DateTime? mine = BuildTimeUtc(SelfPath), installed = BuildTimeUtc(InstalledExe);
            if (!mine.HasValue || !installed.HasValue) return 0;
            return mine.Value.CompareTo(installed.Value);
        }

        /// <summary>The program is in Program Files and the cheque queue exists (or the print spooler cannot say).</summary>
        public static bool IsInstalled
        {
            get
            {
                if (!File.Exists(InstalledExe)) return false;
                try { return Spooler.QueueExists(QueueName); }
                catch (Win32Exception) { return true; } // the print spooler is not answering: cannot tell
            }
        }

        static string UserSid
        {
            get
            {
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                    return id.User != null ? id.User.Value : Environment.UserName;
            }
        }

        /// <summary>One agent per Windows user on this PC, whatever the session, so no cheque is handled twice.</summary>
        static string AgentMutexName { get { return @"Global\SyniqChequePrinterAgent-" + UserSid; } }

        static string SettingsMutexName { get { return @"Local\SyniqChequePrinterSettings-" + UserSid; } }

        public static string WindowTitle { get { return AppName + " " + Version; } }

        [STAThread]
        static int Main(string[] args)
        {
            string mode = args.Length > 0 ? args[0].ToLowerInvariant() : "";
            switch (mode)
            {
                case "/install-machine":
                    return Installer.InstallMachine(Arg(args, 1), Arg(args, 2));
                case "/uninstall-machine":
                    return Installer.UninstallMachine(Arg(args, 1));
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            switch (mode)
            {
                case "/agent":
                    return RunAgent();
                case "/uninstall":
                    return Installer.UninstallInteractive();
                default:
                    return RunSettings();
            }
        }

        static string Arg(string[] args, int i) { return args.Length > i ? args[i] : ""; }

        static int RunAgent()
        {
            Mutex mutex;
            bool created;
            try { mutex = new Mutex(true, AgentMutexName, out created); }
            catch (UnauthorizedAccessException) { return 0; } // already running for this user, started elevated
            using (mutex)
            {
                if (!created) return 0;
                Application.Run(new Agent());
                GC.KeepAlive(mutex);
            }
            return 0;
        }

        /// <summary>One settings window per user: a second start brings the open one to the front (a stale copy could save old values).</summary>
        static int RunSettings()
        {
            Mutex mutex = null;
            bool created;
            try { mutex = new Mutex(true, SettingsMutexName, out created); }
            catch (UnauthorizedAccessException) { created = false; }
            if (!created)
            {
                if (mutex != null) mutex.Dispose();
                IntPtr w = FindWindow(null, WindowTitle);
                if (w != IntPtr.Zero)
                {
                    ShowWindow(w, SW_RESTORE);
                    SetForegroundWindow(w);
                }
                return 0;
            }
            using (mutex)
            {
                Application.Run(new SetupForm());
                GC.KeepAlive(mutex);
            }
            return 0;
        }

        const int SW_RESTORE = 9;
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "FindWindowW")]
        static extern IntPtr FindWindow(string className, string title);
        [DllImport("user32.dll")]
        static extern bool ShowWindow(IntPtr window, int command);
        [DllImport("user32.dll")]
        static extern bool SetForegroundWindow(IntPtr window);

        /// <summary>Whether this user's agent runs (true also when it runs elevated and cannot be looked at).</summary>
        public static bool AgentRunning()
        {
            Mutex m;
            try
            {
                if (!Mutex.TryOpenExisting(AgentMutexName, out m)) return false;
                m.Dispose();
                return true;
            }
            catch (UnauthorizedAccessException) { return true; }
        }

        /// <summary>Starts this program again (not elevated), e.g. the settings window from the tray.</summary>
        public static void StartSelf(string args)
        {
            try
            {
                string exe = File.Exists(InstalledExe) ? InstalledExe : SelfPath;
                using (Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false })) { }
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        /// <summary>
        /// Starts the background part (the installed copy) for this user and waits up to 5 s until it runs; false
        /// when it did not come up. Callers check RunningAsSessionUser first.
        /// </summary>
        public static bool StartAgent()
        {
            string exe = File.Exists(InstalledExe) ? InstalledExe : SelfPath;
            using (Process.Start(new ProcessStartInfo(exe, "/agent") { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) })) { }
            for (int i = 0; i < 50; i++)
            {
                if (AgentRunning()) return true;
                Thread.Sleep(100);
            }
            return AgentRunning();
        }

        [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "WTSQuerySessionInformationW")]
        static extern bool WTSQuerySessionInformation(IntPtr server, int sessionId, int infoClass, out IntPtr buffer, out int bytes);
        [DllImport("wtsapi32.dll")]
        static extern void WTSFreeMemory(IntPtr memory);
        const int WTS_CURRENT_SESSION = -1, WTSUserName = 5;

        /// <summary>
        /// False when this program runs as another account than the one signed in to this Windows session (someone typed
        /// an administrator's name and password into Windows' question): an agent started from here would serve that
        /// account, not the person printing cheques.
        /// </summary>
        public static bool RunningAsSessionUser()
        {
            IntPtr buf;
            int bytes;
            if (!WTSQuerySessionInformation(IntPtr.Zero, WTS_CURRENT_SESSION, WTSUserName, out buf, out bytes)) return true;
            try
            {
                string user = Marshal.PtrToStringUni(buf);
                return string.IsNullOrEmpty(user) || string.Equals(user, Environment.UserName, StringComparison.OrdinalIgnoreCase);
            }
            finally { WTSFreeMemory(buf); }
        }

        /// <summary>
        /// Runs this program elevated (Windows asks "Do you want to allow this app ...") with the given arguments plus a
        /// result file, and waits. Returns "OK", an error text, or null when the user said No.
        /// </summary>
        public static string RunMachineStep(params string[] args)
        {
            string resultFile = Path.Combine(Path.GetTempPath(), "syniq-cheque-setup-" + Guid.NewGuid().ToString("N") + ".txt");
            var cmd = new StringBuilder();
            foreach (string a in args) cmd.Append(Quote(a)).Append(' ');
            cmd.Append(Quote(resultFile));
            var psi = new ProcessStartInfo(SelfPath, cmd.ToString()) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
            try
            {
                using (Process p = Process.Start(psi))
                {
                    p.WaitForExit();
                }
            }
            catch (Win32Exception ex)
            {
                if (ex.NativeErrorCode == ERROR_CANCELLED) return null;
                return "Windows did not run the setup step: " + ex.Message;
            }
            catch (Exception ex)
            {
                return "Windows did not run the setup step: " + ex.Message;
            }
            try
            {
                if (!File.Exists(resultFile)) return "The setup step ended without reporting back.";
                string r = File.ReadAllText(resultFile, Encoding.UTF8).Trim();
                return r.Length == 0 ? "The setup step ended without reporting back." : r;
            }
            finally
            {
                try { File.Delete(resultFile); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        static string Quote(string a)
        {
            if (a.Length > 0 && a.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return a;
            var sb = new StringBuilder("\"");
            int slashes = 0;
            foreach (char c in a)
            {
                if (c == '\\') { slashes++; continue; }
                if (c == '"') { sb.Append('\\', slashes * 2 + 1).Append('"'); slashes = 0; continue; }
                sb.Append('\\', slashes).Append(c);
                slashes = 0;
            }
            sb.Append('\\', slashes * 2).Append('"');
            return sb.ToString();
        }

        static Icon icon;

        /// <summary>The program's icon (embedded at build time), or Windows' printer-ish default.</summary>
        public static Icon AppIcon()
        {
            if (icon != null) return icon;
            try
            {
                using (Stream s = typeof(Program).Assembly.GetManifestResourceStream("Syniq.ChequePrinter.app.ico"))
                {
                    if (s != null) icon = new Icon(s, SystemInformation.SmallIconSize);
                }
            }
            catch (ArgumentException) { }
            return icon ?? (icon = SystemIcons.Application);
        }

        public static Icon AppIconLarge()
        {
            try
            {
                using (Stream s = typeof(Program).Assembly.GetManifestResourceStream("Syniq.ChequePrinter.app.ico"))
                {
                    if (s != null) return new Icon(s, SystemInformation.IconSize);
                }
            }
            catch (ArgumentException) { }
            return AppIcon();
        }
    }
}
