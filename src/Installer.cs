using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Printing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Syniq.ChequePrinter
{
    /// <summary>
    /// The machine-wide part of setup and uninstall (runs elevated): the program in Program Files, the "Syniq cheque"
    /// paper size, the "nul:" port, the paused "Syniq Cheque Printer" queue, start-at-sign-in and Apps &amp; features.
    /// </summary>
    internal static class Installer
    {
        const string RunKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
        const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\SyniqChequePrinter";
        const int ERROR_UNKNOWN_PRINTER_DRIVER = 1797;

        /// <summary>
        /// Spool a job completely before sending it to the port, and keep it after: if someone resumes the queue in
        /// Windows, a cheque is then kept (as "printed" to nul:) for the agent instead of being thrown away.
        /// </summary>
        const uint QueueAttributes = Spooler.PRINTER_ATTRIBUTE_QUEUED | Spooler.PRINTER_ATTRIBUTE_KEEPPRINTEDJOBS;

        static string ShortcutPath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), Program.AppName + ".lnk"); }
        }

        static void WriteResult(string file, string text)
        {
            if (string.IsNullOrEmpty(file)) return;
            try { File.WriteAllText(file, text, Encoding.UTF8); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        /// <summary>"/install-machine &lt;settings base64&gt; &lt;result file&gt;": install or repair, idempotent.</summary>
        public static int InstallMachine(string settingsB64, string resultFile)
        {
            try
            {
                Settings s = Settings.FromBase64(settingsB64);
                try
                {
                    SetupQueue(s); // first: when the printer cannot be made, nothing else is left behind
                    // The settings right after the paper size, so the size Chrome prints on and the leaf size the cheque
                    // printer expects agree even when a later step fails (a failed upgrade keeps the old program running).
                    PrepareDataDir(Settings.MachineDataDir, true);
                    SaveMachineSettings(s, Settings.MachineDataDir);
                }
                catch
                {
                    KeepFormWithSettings(s);
                    throw;
                }
                CopySelf();
                Register();
                WriteResult(resultFile, "OK");
                return 0;
            }
            catch (Exception ex)
            {
                WriteResult(resultFile, ex.Message);
                return 1;
            }
        }

        /// <summary>
        /// After the new settings could not be stored: the paper size was already made for the new leaf, so make it fit
        /// the leaf of the settings.ini that is still there - or every cheque would be refused for the wrong size.
        /// </summary>
        static void KeepFormWithSettings(Settings attempted)
        {
            try
            {
                Settings onDisk = Settings.LoadFrom(Settings.MachineDataDir);
                if (onDisk != null && (Math.Abs(onDisk.LeafWidthMm - attempted.LeafWidthMm) > 0.01 || Math.Abs(onDisk.LeafHeightMm - attempted.LeafHeightMm) > 0.01))
                    SetupQueue(onDisk);
            }
            catch (Exception) { } // the settings window reports a paper size that does not fit (MachineProblem)
        }

        /// <summary>Makes (or repairs) the paper size, the port and the paused cheque queue. Undoes what it created if it fails.</summary>
        public static void SetupQueue(Settings s)
        {
            // The paper size Chrome will offer: narrow side across, like every Windows paper size; landscape turns it to 172 x 74.
            bool formCreated = Spooler.SaveForm(Program.FormName, s.LeafHeightMm, s.LeafWidthMm) == "created";
            bool queueCreated = false;
            try
            {
                if (!Spooler.PortExists(Program.Port)) Spooler.AddLocalPort(Program.Port);
                if (Spooler.QueueExists(Program.QueueName))
                {
                    QueueInfo qi = Spooler.Info(Program.QueueName);
                    if (!Program.IsChequeDriver(qi.Driver))
                    {
                        Spooler.DeleteQueue(Program.QueueName);
                        AddChequeQueue();
                        queueCreated = true;
                    }
                    else if (!string.Equals(qi.Port, Program.Port, StringComparison.OrdinalIgnoreCase))
                    {
                        Spooler.SetAttributesAndPort(Program.QueueName, 0, 0, Program.Port);
                    }
                }
                else
                {
                    AddChequeQueue();
                    queueCreated = true;
                }
                if (!Spooler.IsPaused(Program.QueueName)) Spooler.Pause(Program.QueueName);
                Spooler.SetAttributesAndPort(Program.QueueName, QueueAttributes, 0, null);
                SetQueueDefaults(s);
                if (!Spooler.IsPaused(Program.QueueName)) Spooler.Pause(Program.QueueName);
            }
            catch
            {
                if (queueCreated) { try { Spooler.DeleteQueue(Program.QueueName); } catch (Exception) { } }
                if (formCreated) { try { Spooler.RemoveForm(Program.FormName); } catch (Exception) { } }
                throw;
            }
        }

        /// <summary>
        /// Adds the queue. It starts running, but keeps every job from the first moment, so nothing printed to it can be
        /// lost before SetupQueue pauses it (and SetupQueue removes it again if anything after this fails).
        /// </summary>
        static void AddChequeQueue()
        {
            try { AddQueue(Program.Driver); }
            catch (Win32Exception ex)
            {
                if (ex.NativeErrorCode != ERROR_UNKNOWN_PRINTER_DRIVER) throw;
                // Windows 11 may ship with the XPS Document Writer feature off: turn it on, then try once more.
                EnableXpsServices();
                try { AddQueue(Program.Driver); }
                catch (Win32Exception ex2)
                {
                    if (ex2.NativeErrorCode != ERROR_UNKNOWN_PRINTER_DRIVER) throw;
                    // Newer Windows 11 builds no longer have the XPS Document Writer driver at all (the feature reports
                    // "installed" and still none is there): build the queue on Microsoft Print To PDF instead.
                    try { AddQueue(Program.FallbackDriver); }
                    catch (Win32Exception ex3)
                    {
                        if (ex3.NativeErrorCode == ERROR_UNKNOWN_PRINTER_DRIVER)
                            throw new ChequeProblem("Windows has neither \"Microsoft XPS Document Writer\" nor \"Microsoft Print to PDF\" on this PC. "
                                + "Turn one on (Settings > System > Optional features, or Control Panel > Programs > Turn Windows features on or off), then run setup again.");
                        throw;
                    }
                }
            }
        }

        static void AddQueue(string driver)
        {
            Spooler.AddQueue(Program.QueueName, driver, Program.Port, "Syniq cheques - printed on the printer chosen in Syniq Cheque Printer settings", QueueAttributes);
        }

        static void EnableXpsServices()
        {
            string dism = Path.Combine(Environment.SystemDirectory, "dism.exe");
            if (!File.Exists(dism)) return;
            var psi = new ProcessStartInfo(dism, "/online /enable-feature /featurename:Printing-XPSServices-Features /all /norestart /quiet")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using (Process p = Process.Start(psi))
            {
                if (!p.WaitForExit(10 * 60 * 1000))
                {
                    try { p.Kill(); } catch (Exception) { }
                }
            }
        }

        /// <summary>
        /// The cheque printer's default paper = the "Syniq cheque" form, landscape: Chrome then prints the 172 x 74 mm PDF 1:1.
        /// On the Print To PDF stand-in (no XPS Document Writer on this Windows) the form cannot appear - that driver offers
        /// only its own fixed list of sizes - so the default is A4 landscape instead: Chrome draws the cheque on it inside
        /// one clipped leaf-sized area, and the agent finds that area and lays it out as usual (XpsLeaf.FindLeafRect).
        /// </summary>
        static void SetQueueDefaults(Settings s)
        {
            PrinterCaps caps = PrinterCaps.Read(Program.QueueName);
            MediaChoice form = null;
            foreach (MediaChoice m in caps.Media)
            {
                if (string.Equals(m.Display, Program.FormName, StringComparison.OrdinalIgnoreCase)) { form = m; break; }
            }
            bool standIn = false;
            if (form == null && string.Equals(Spooler.DriverOf(Program.QueueName), Program.FallbackDriver, StringComparison.OrdinalIgnoreCase))
            {
                form = StandInPaper(caps, s);
                standIn = form != null;
            }
            if (form == null) throw new ChequeProblem("The paper size \"" + Program.FormName + "\" did not appear on the cheque printer.");

            var sb = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?><psf:PrintTicket");
            foreach (var kv in caps.Namespaces) sb.Append(" xmlns:").Append(kv.Key).Append("=\"").Append(System.Security.SecurityElement.Escape(kv.Value)).Append('"');
            sb.Append(" version=\"1\">");
            sb.Append("<psf:Feature name=\"psk:PageMediaSize\"><psf:Option name=\"").Append(form.Option).Append("\"/></psf:Feature>");
            sb.Append("<psf:Feature name=\"psk:PageOrientation\"><psf:Option name=\"psk:Landscape\"/></psf:Feature>");
            // Keep any picture in the captured cheque lossless (the writer's default is medium-quality JPEG).
            if (caps.Has("ns0000:JobImageType", "ns0000:PNG")) sb.Append("<psf:Feature name=\"ns0000:JobImageType\"><psf:Option name=\"ns0000:PNG\"/></psf:Feature>");
            sb.Append("</psf:PrintTicket>");

            using (var server = new LocalPrintServer())
            using (var q = new PrintQueue(server, Program.QueueName, PrintSystemDesiredAccess.AdministratePrinter))
            {
                PrintTicket delta;
                using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(sb.ToString()))) delta = new PrintTicket(ms);
                ValidationResult r = q.MergeAndValidatePrintTicket(q.DefaultPrintTicket, delta);
                PrintTicket t = r.ValidatedPrintTicket;
                double w = t.PageMediaSize != null && t.PageMediaSize.Width.HasValue ? Layout.ToMm(t.PageMediaSize.Width.Value) : 0;
                double h = t.PageMediaSize != null && t.PageMediaSize.Height.HasValue ? Layout.ToMm(t.PageMediaSize.Height.Value) : 0;
                double wantW = standIn ? form.WidthMm : s.LeafHeightMm, wantH = standIn ? form.HeightMm : s.LeafWidthMm;
                if (Math.Abs(w - wantW) > 0.6 || Math.Abs(h - wantH) > 0.6)
                    throw new ChequeProblem(string.Format("The cheque printer would not take the cheque paper size (it offered {0:0.#} x {1:0.#} mm).", w, h));
                q.DefaultPrintTicket = t;
                q.Commit();
            }
        }

        /// <summary>The stand-in queue's paper: A4 if offered, else the smallest offered size the leaf fits on in landscape.</summary>
        static MediaChoice StandInPaper(PrinterCaps caps, Settings s)
        {
            MediaChoice best = null;
            foreach (MediaChoice m in caps.Media)
            {
                if (m.Option == "psk:ISOA4") return m;
                if (m.WidthMm > m.HeightMm || m.WidthMm + 0.5 < s.LeafHeightMm || m.HeightMm + 0.5 < s.LeafWidthMm) continue;
                if (best == null || m.WidthMm * m.HeightMm < best.WidthMm * best.HeightMm) best = m;
            }
            return best;
        }

        /// <summary>
        /// Stops agents (they run the installed exe): in this Windows session only for an upgrade (other sessions keep
        /// the old copy until they sign in again), in every session for uninstall. Returns a problem text or null.
        /// </summary>
        static string StopAgents(bool allSessions)
        {
            int me = Process.GetCurrentProcess().Id, mySession = Process.GetCurrentProcess().SessionId;
            try
            {
                using (var search = new ManagementObjectSearcher("SELECT ProcessId, SessionId, CommandLine FROM Win32_Process WHERE Name = '" + Program.ExeName + "'"))
                {
                    foreach (ManagementObject mo in search.Get())
                    {
                        int pid = Convert.ToInt32(mo["ProcessId"]);
                        int session = Convert.ToInt32(mo["SessionId"]);
                        string cmd = mo["CommandLine"] as string ?? "";
                        if (pid == me || cmd.IndexOf("/agent", StringComparison.OrdinalIgnoreCase) < 0) continue;
                        if (!allSessions && session != mySession) continue;
                        try
                        {
                            using (Process p = Process.GetProcessById(pid))
                            {
                                p.Kill();
                                p.WaitForExit(5000);
                            }
                        }
                        catch (Exception) { }
                    }
                }
                return null;
            }
            catch (Exception ex)
            {
                return "The running cheque printer could not be stopped (" + ex.Message + "); it stops when the user signs out.";
            }
        }

        /// <summary>
        /// Puts this exe in Program Files, unless the same one is there already (then nothing needs stopping). The new
        /// copy is written beside the installed one first, so a copy that fails (disk full, antivirus) leaves the working
        /// version in place.
        /// </summary>
        static void CopySelf()
        {
            Directory.CreateDirectory(Program.InstallDir);
            foreach (string old in Directory.GetFiles(Program.InstallDir, Program.ExeName + ".old*"))
            {
                try { File.Delete(old); } catch (Exception) { } // still running in another session: next time
            }
            string src = Path.GetFullPath(Program.SelfPath), dst = Path.GetFullPath(Program.InstalledExe), fresh = dst + ".new";
            if (string.Equals(src, dst, StringComparison.OrdinalIgnoreCase) || SameFiles(src, dst)) return;
            if (File.Exists(fresh)) File.Delete(fresh);
            File.Copy(src, fresh, false);
            StopAgents(false);
            string aside = null;
            if (File.Exists(dst))
            {
                // Renaming works even while another Windows session still runs it (that session keeps it until it signs in again).
                aside = dst + ".old-" + Guid.NewGuid().ToString("N");
                File.Move(dst, aside);
            }
            try { File.Move(fresh, dst); }
            catch
            {
                if (aside != null) { try { File.Move(aside, dst); } catch (Exception) { } }
                throw;
            }
            if (aside != null) { try { File.Delete(aside); } catch (Exception) { } }
        }

        /// <summary>Whether two files hold the same bytes (the downloaded copy and the installed one).</summary>
        public static bool SameFiles(string a, string b)
        {
            try
            {
                if (!File.Exists(a) || !File.Exists(b) || new FileInfo(a).Length != new FileInfo(b).Length) return false;
                byte[] x = File.ReadAllBytes(a), y = File.ReadAllBytes(b);
                for (int i = 0; i < x.Length; i++) if (x[i] != y[i]) return false;
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        static bool IsLink(string path)
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }

        /// <summary>
        /// The settings folder: only administrators (and Windows) may add, delete or rename anything in it; every user
        /// may read it and change settings.ini itself (see SaveMachineSettings). A link put there instead of a folder
        /// is removed, so the elevated setup never writes through it. strict = false only for tests without admin rights.
        /// </summary>
        public static void PrepareDataDir(string dir, bool strict)
        {
            string parent = Path.GetDirectoryName(dir);
            if (Directory.Exists(parent) && IsLink(parent))
                throw new ChequeProblem("The folder \"" + parent + "\" is a link to another place, so setup will not write there. Remove it and run setup again.");
            if (Directory.Exists(dir) && IsLink(dir)) Directory.Delete(dir); // the link only, never what it points to
            Directory.CreateDirectory(dir);

            var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
            const InheritanceFlags both = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            var sec = new DirectorySecurity();
            sec.SetAccessRuleProtection(true, false);
            sec.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl, both, PropagationFlags.None, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl, both, PropagationFlags.None, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(users, FileSystemRights.ReadAndExecute, both, PropagationFlags.None, AccessControlType.Allow));
            Directory.SetAccessControl(dir, sec);
            try
            {
                // An owner may always change the permissions: it must not be a user who made the folder beforehand.
                var owner = new DirectorySecurity();
                owner.SetOwner(admins);
                Directory.SetAccessControl(dir, owner);
            }
            catch (Exception)
            {
                if (strict) throw;
            }
        }

        /// <summary>Writes settings.ini fresh (never through a link left in its place) and lets every user change it.</summary>
        public static void SaveMachineSettings(Settings s, string dir)
        {
            string file = Path.Combine(dir, "settings.ini"), tmp = file + ".new";
            if (File.Exists(tmp)) File.Delete(tmp);
            File.WriteAllText(tmp, s.Serialize(), new UTF8Encoding(false));
            ReplaceWith(tmp, file);
            AllowUsersToChange(file);
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool MoveFileEx(string existing, string target, uint flags);
        const uint MOVEFILE_REPLACE_EXISTING = 0x1, MOVEFILE_WRITE_THROUGH = 0x8;

        /// <summary>
        /// Puts fresh in place of file in one rename: whoever reads it (the cheque printer, a settings window) finds the
        /// old file or the new one, never none or half of one. Tried again for a moment while a reader has it open.
        /// </summary>
        static void ReplaceWith(string fresh, string file)
        {
            for (int attempt = 1; ; attempt++)
            {
                if (MoveFileEx(fresh, file, MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH)) return;
                int error = Marshal.GetLastWin32Error();
                const int ERROR_ACCESS_DENIED = 5, ERROR_SHARING_VIOLATION = 32;
                if (attempt >= 20 || (error != ERROR_ACCESS_DENIED && error != ERROR_SHARING_VIOLATION)) throw new Win32Exception(error);
                System.Threading.Thread.Sleep(100);
            }
        }

        /// <summary>Every user may rewrite this file (not delete or rename it: the folder does not allow that).</summary>
        public static void AllowUsersToChange(string file)
        {
            FileSecurity fs = File.GetAccessControl(file);
            fs.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
                FileSystemRights.Write | FileSystemRights.ReadAndExecute, AccessControlType.Allow));
            File.SetAccessControl(file, fs);
        }

        static void Register()
        {
            string exe = Program.InstalledExe;
            using (RegistryKey run = Registry.LocalMachine.CreateSubKey(RunKey))
            {
                run.SetValue(Program.AppName, "\"" + exe + "\" /agent");
            }
            using (RegistryKey u = Registry.LocalMachine.CreateSubKey(UninstallKey))
            {
                u.SetValue("DisplayName", Program.AppName);
                u.SetValue("DisplayVersion", Program.Version);
                u.SetValue("Publisher", "Syniq");
                u.SetValue("InstallLocation", Program.InstallDir);
                u.SetValue("DisplayIcon", exe);
                u.SetValue("UninstallString", "\"" + exe + "\" /uninstall");
                u.SetValue("NoModify", 1, RegistryValueKind.DWord);
                u.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                u.SetValue("EstimatedSize", (int)Math.Max(1, new FileInfo(exe).Length / 1024), RegistryValueKind.DWord);
            }
            try { MakeShortcut(ShortcutPath, exe, "/settings", "Choose the printer and adjust the Syniq cheque position"); }
            catch (Exception) { }
        }

        static void MakeShortcut(string lnkPath, string target, string args, string description)
        {
            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return;
            object shell = Activator.CreateInstance(shellType);
            object lnk = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnkPath });
            Type t = lnk.GetType();
            t.InvokeMember("TargetPath", BindingFlags.SetProperty, null, lnk, new object[] { target });
            t.InvokeMember("Arguments", BindingFlags.SetProperty, null, lnk, new object[] { args });
            t.InvokeMember("Description", BindingFlags.SetProperty, null, lnk, new object[] { description });
            t.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, lnk, new object[] { Path.GetDirectoryName(target) });
            t.InvokeMember("Save", BindingFlags.InvokeMethod, null, lnk, null);
        }

        static bool RunValuePresent()
        {
            using (RegistryKey run = Registry.LocalMachine.OpenSubKey(RunKey))
                return run != null && run.GetValue(Program.AppName) != null;
        }

        /// <summary>
        /// What is wrong with the installed machine-wide parts (a read-only check, no admin rights needed), or null.
        /// A wrong answer here only costs a needless Windows permission question on Save.
        /// </summary>
        public static string MachineProblem()
        {
            try
            {
                if (!File.Exists(Program.InstalledExe)) return "the program is missing from Program Files.";
                QueueInfo qi;
                try { qi = Spooler.Info(Program.QueueName); }
                catch (Win32Exception ex)
                {
                    return ex.NativeErrorCode == Spooler.ERROR_INVALID_PRINTER_NAME ? "the printer \"" + Program.QueueName + "\" is missing." : null;
                }
                if (!Program.IsChequeDriver(qi.Driver)) return "the printer \"" + Program.QueueName + "\" was given another driver.";
                if (!string.Equals(qi.Port, Program.Port, StringComparison.OrdinalIgnoreCase)) return "the printer \"" + Program.QueueName + "\" was set to print to " + qi.Port + ".";
                if ((qi.Attributes & QueueAttributes) != QueueAttributes) return "the printer \"" + Program.QueueName + "\" was changed in Windows.";
                double[] form = Spooler.FormSizeMm(Program.FormName);
                if (form == null) return "the paper size \"" + Program.FormName + "\" is missing.";
                Settings s = Settings.Load();
                if (s == null) return "its settings are missing.";
                if (!FormFits(form, s)) return "the paper size \"" + Program.FormName + "\" is not the size of the cheque leaf.";
                if (!RunValuePresent()) return "it would not start when someone signs in.";
                return null;
            }
            catch (Exception) { return null; }
        }

        /// <summary>
        /// Whether the "Syniq cheque" paper size is there and the size of this leaf: Chrome prints the cheque on it 1:1,
        /// and the agent places it by the leaf size in the settings. True when it cannot be told.
        /// </summary>
        public static bool FormMatches(Settings s)
        {
            try
            {
                double[] form = Spooler.FormSizeMm(Program.FormName);
                return form != null && FormFits(form, s);
            }
            catch (Exception) { return true; }
        }

        /// <summary>The form is defined narrow side across (as Windows paper sizes are): leaf height x leaf width.</summary>
        static bool FormFits(double[] form, Settings s)
        {
            return Math.Abs(form[0] - s.LeafHeightMm) < 0.05 && Math.Abs(form[1] - s.LeafWidthMm) < 0.05;
        }

        /// <summary>Whether anything setup makes is on this PC (so Uninstall is offered even after a failed install).</summary>
        public static bool AnyPartPresent()
        {
            try
            {
                if (File.Exists(Program.InstalledExe) || Directory.Exists(Settings.MachineDataDir)) return true;
                using (RegistryKey u = Registry.LocalMachine.OpenSubKey(UninstallKey)) if (u != null) return true;
                try { if (Spooler.QueueExists(Program.QueueName)) return true; } catch (Win32Exception) { }
                try { if (Spooler.FormExists(Program.FormName)) return true; } catch (Win32Exception) { }
                return false;
            }
            catch (Exception) { return false; }
        }

        /// <summary>"/uninstall-machine &lt;result file&gt;": removes everything setup added.</summary>
        public static int UninstallMachine(string resultFile)
        {
            var problems = new StringBuilder();
            string stopped = StopAgents(true);
            if (stopped != null) problems.AppendLine(stopped);
            Try(problems, delegate { Spooler.DeleteQueue(Program.QueueName); });
            Try(problems, delegate { Spooler.RemoveForm(Program.FormName); });
            Try(problems, delegate
            {
                using (RegistryKey run = Registry.LocalMachine.OpenSubKey(RunKey, true)) { if (run != null) run.DeleteValue(Program.AppName, false); }
            });
            Try(problems, delegate { Registry.LocalMachine.DeleteSubKeyTree(UninstallKey, false); });
            Try(problems, delegate { if (File.Exists(ShortcutPath)) File.Delete(ShortcutPath); });
            Try(problems, delegate
            {
                string dir = Settings.MachineDataDir;
                if (!Directory.Exists(dir)) return;
                if (IsLink(dir)) Directory.Delete(dir); // the link only
                else Directory.Delete(dir, true);
            });
            Try(problems, delegate { RemoveInstallDir(); });
            WriteResult(resultFile, problems.Length == 0 ? "OK" : problems.ToString().Trim());
            return problems.Length == 0 ? 0 : 1;
        }

        static void Try(StringBuilder problems, Action a)
        {
            try { a(); }
            catch (Exception ex) { problems.AppendLine(ex.Message); }
        }

        /// <summary>
        /// Removes Program Files\Syniq\Cheque Printer. A copy still running from it (this step, or the window that asked
        /// for the removal and still shows its message) keeps its exe locked: cmd then tries every 2 s for 10 minutes.
        /// </summary>
        static void RemoveInstallDir()
        {
            string dir = Program.InstallDir, parent = Path.GetDirectoryName(dir);
            if (!Directory.Exists(dir)) return;
            try
            {
                Directory.Delete(dir, true);
                try { Directory.Delete(parent); } catch (IOException) { } catch (UnauthorizedAccessException) { } // only when empty
                return;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            RemoveLater(dir, parent, 300);
        }

        /// <summary>A hidden cmd that tries to remove dir (then parent, if empty) every 2 s, at most tries times.</summary>
        public static void RemoveLater(string dir, string parent, int tries)
        {
            string script = "for /l %i in (1,1," + tries + ") do @(ping -n 3 127.0.0.1 >nul & rmdir /s /q \"" + dir + "\" 2>nul & if not exist \"" + dir
                + "\" (rmdir \"" + parent + "\" 2>nul & exit 0))";
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /c " + script)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = Environment.SystemDirectory,
            };
            using (Process.Start(psi)) { }
        }

        /// <summary>"/uninstall" (Apps &amp; features): asks, elevates, removes.</summary>
        public static int UninstallInteractive()
        {
            if (MessageBox.Show("Remove the Syniq Cheque Printer from this PC?\n\nThe printer \"" + Program.QueueName + "\" disappears from Chrome.",
                    Program.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return 1;
            string result = Program.RunMachineStep("/uninstall-machine");
            if (result == null) return 1;
            if (result == "OK")
            {
                MessageBox.Show("The Syniq Cheque Printer has been removed.", Program.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 0;
            }
            MessageBox.Show(NotRemovedText(result), Program.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return 1;
        }

        public static string NotRemovedText(string result)
        {
            return "The Syniq Cheque Printer was NOT completely removed:\n\n" + result + "\n\nTry Uninstall again, or ask IT.";
        }
    }
}
