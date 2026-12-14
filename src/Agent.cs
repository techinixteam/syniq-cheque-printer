using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Syniq.ChequePrinter
{
    /// <summary>The agent's log, one per Windows user: %LOCALAPPDATA%\Syniq\Cheque Printer\agent.log. No payee or amount.</summary>
    internal static class Log
    {
        public static string Dir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Syniq", "Cheque Printer"); } }
        public static string FilePath { get { return Path.Combine(Dir, "agent.log"); } }

        public static void Write(string line)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                var fi = new FileInfo(FilePath);
                if (fi.Exists && fi.Length > 1024 * 1024)
                {
                    string old = FilePath + ".1";
                    if (File.Exists(old)) File.Delete(old);
                    File.Move(FilePath, old);
                }
                File.AppendAllText(FilePath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "  " + line + Environment.NewLine, Encoding.UTF8);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// What the agent keeps per Windows user, next to its log: the user's own default printer (put back when Windows
    /// makes the cheque printer the default), and the cheques already handled - written down BEFORE a cheque goes to
    /// the printer, so an agent that restarts (or is stopped half-way) never prints one twice.
    /// </summary>
    internal static class UserState
    {
        public const char Sending = 'S', Printed = 'P', NotPrinted = 'F';

        static string DefaultFile { get { return Path.Combine(Log.Dir, "previous-default-printer.txt"); } }
        static string JobsFile { get { return Path.Combine(Log.Dir, "handled-cheques.txt"); } }

        public static string LoadPreviousDefault()
        {
            try { return File.Exists(DefaultFile) ? File.ReadAllText(DefaultFile, Encoding.UTF8).Trim() : null; }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        /// <summary>Remembers the user's default printer (never the cheque printer itself).</summary>
        public static void SavePreviousDefault(string printer)
        {
            if (string.IsNullOrEmpty(printer) || string.Equals(printer, Program.QueueName, StringComparison.OrdinalIgnoreCase)) return;
            if (string.Equals(printer, LoadPreviousDefault(), StringComparison.OrdinalIgnoreCase)) return;
            try
            {
                Directory.CreateDirectory(Log.Dir);
                File.WriteAllText(DefaultFile, printer, new UTF8Encoding(false));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        /// <summary>Handled cheques still in the queue: job key ("id-submitted ticks") -> Sending / Printed / NotPrinted.</summary>
        public static Dictionary<string, char> LoadJobs()
        {
            var d = new Dictionary<string, char>(StringComparer.Ordinal);
            try
            {
                if (!File.Exists(JobsFile)) return d;
                foreach (string line in File.ReadAllLines(JobsFile, Encoding.UTF8))
                {
                    string t = line.Trim();
                    if (t.Length > 2 && t[1] == ' ') d[t.Substring(2)] = t[0];
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return d;
        }

        public static void SetJob(string key, char state)
        {
            Dictionary<string, char> d = LoadJobs();
            d[key] = state;
            DropOld(d);
            SaveJobs(d);
        }

        /// <summary>
        /// How long a handled cheque is remembered, counted from when it was sent (with room for clock changes). Not
        /// just while it is listed: one incomplete listing (a print spooler restarting) must not make it look new.
        /// </summary>
        static readonly TimeSpan Remember = TimeSpan.FromDays(3);

        public static void PruneOld()
        {
            Dictionary<string, char> d = LoadJobs();
            if (DropOld(d)) SaveJobs(d);
        }

        /// <summary>Removes the cheques sent before the Remember period; true when any were.</summary>
        public static bool DropOld<T>(Dictionary<string, T> d)
        {
            long limit = (DateTime.UtcNow - Remember).Ticks;
            var old = new List<string>();
            foreach (string key in d.Keys)
            {
                int dash = key.IndexOf('-');
                long ticks;
                if (dash < 0 || !long.TryParse(key.Substring(dash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out ticks) || ticks < limit) old.Add(key);
            }
            foreach (string key in old) d.Remove(key);
            return old.Count > 0;
        }

        static void SaveJobs(Dictionary<string, char> jobs)
        {
            try
            {
                Directory.CreateDirectory(Log.Dir);
                var sb = new StringBuilder();
                foreach (var kv in jobs) sb.Append(kv.Value).Append(' ').Append(kv.Key).AppendLine();
                File.WriteAllText(JobsFile, sb.ToString(), new UTF8Encoding(false));
            }
            catch (IOException ex) { Log.Write("cannot save the list of handled cheques: " + ex.Message); }
            catch (UnauthorizedAccessException ex) { Log.Write("cannot save the list of handled cheques: " + ex.Message); }
        }
    }

    /// <summary>
    /// Runs in each Windows user's session (started at sign-in). Watches the "Syniq Cheque Printer" queue for that
    /// user's jobs, prints each on the real printer from the settings, then removes it from the queue.
    /// </summary>
    internal sealed class Agent : ApplicationContext
    {
        /// <summary>A job sent just before the agent started was sent while it was starting up, not while it was stopped.</summary>
        const int StartGraceSeconds = 2;
        /// <summary>What SetJob says for a job that is no longer in the queue.</summary>
        const int ERROR_INVALID_PARAMETER = 87;

        const int ERROR_ACCESS_DENIED = 5;

        readonly NotifyIcon tray;
        readonly System.Windows.Forms.Timer timer;
        /// <summary>The local print helper Syniq's Print cheque talks to (2026-12-13), and the UI thread its notes go through.</summary>
        readonly LocalHelper helper;
        readonly SynchronizationContext ui;
        /// <summary>When the agent started, by the PC clock; moved back with the clock if someone sets it back (see FollowClock).</summary>
        DateTime startedUtc = DateTime.UtcNow;
        readonly Stopwatch sinceStart = Stopwatch.StartNew();
        /// <summary>
        /// Each listed job as first seen: whether it was sent before this agent started, and when it was first listed
        /// (AgentTime). Judged once, so setting the PC clock back later cannot make an old job look new and print it.
        /// </summary>
        readonly Dictionary<string, Seen> seen = new Dictionary<string, Seen>(StringComparer.Ordinal);
        sealed class Seen { public bool BeforeStart; public TimeSpan At; }
        /// <summary>
        /// The jobs this agent has taken on, each claimed with a machine-wide name until it leaves the queue, so another
        /// agent under the same user name (another session) never handles it too.
        /// </summary>
        readonly Dictionary<string, Mutex> claims = new Dictionary<string, Mutex>(StringComparer.Ordinal);
        /// <summary>What this agent did with each job (as in handled-cheques.txt), in case that file cannot be written.</summary>
        readonly Dictionary<string, char> handledHere = new Dictionary<string, char>(StringComparer.Ordinal);
        /// <summary>Jobs this account may not read: sent by another account with the same user name (PC\ahmed and CORP\ahmed).</summary>
        readonly HashSet<string> notOurs = new HashSet<string>(StringComparer.Ordinal);
        /// <summary>Jobs the spooler would not open for another reason (see Readable), and those already reported.</summary>
        readonly Dictionary<string, Unreadable> unreadable = new Dictionary<string, Unreadable>(StringComparer.Ordinal);
        readonly HashSet<string> unreadableTold = new HashSet<string>(StringComparer.Ordinal);
        /// <summary>A run of failed opens, on AgentTime: when it began and when the last one was.</summary>
        sealed class Unreadable { public TimeSpan Since, Last; }
        /// <summary>Failures further apart than this (the spooler was down, the PC asleep) are not "poll after poll".</summary>
        static readonly TimeSpan PollGap = TimeSpan.FromSeconds(15);
        bool busy;
        /// <summary>Deadlines on the agent's own stopwatch, never on the PC clock: setting that back must not stop them.</summary>
        TimeSpan nextDefaultCheck = TimeSpan.Zero, nextPauseAttempt = TimeSpan.Zero, nextPauseWarning = TimeSpan.Zero, nextPausedLog = TimeSpan.Zero;
        TimeSpan AgentTime { get { return sinceStart.Elapsed; } }
        string lastOtherDefault;
        bool warnedMissing, spoolerDown;

        public Agent()
        {
            lastOtherDefault = UserState.LoadPreviousDefault();
            UserState.PruneOld();
            tray = new NotifyIcon { Icon = Program.AppIcon(), Text = Program.AppName, Visible = true };
            var menu = new ContextMenuStrip();
            // The SyniQ title row: the app tile, the name in bold cobalt; it opens the settings like a double-click.
            var title = new ToolStripMenuItem(Program.AppName, Program.AppIcon().ToBitmap(), delegate { Program.StartSelf("/settings"); });
            title.Font = new System.Drawing.Font(menu.Font, System.Drawing.FontStyle.Bold);
            title.ForeColor = Brand.Cobalt;
            menu.Items.Add(title);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Settings...", null, delegate { Program.StartSelf("/settings"); });
            menu.Items.Add("Print alignment test", null, delegate { PrintTest(); });
            menu.Items.Add("Open log", null, delegate { OpenLog(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Stop the cheque printer", null, delegate { Stop(); });
            tray.ContextMenuStrip = menu;
            tray.DoubleClick += delegate { Program.StartSelf("/settings"); };

            timer = new System.Windows.Forms.Timer { Interval = 1000 };
            timer.Tick += delegate { Tick(); };
            timer.Start();
            Log.Write("agent " + Program.Version + " started for " + Environment.UserDomainName + "\\" + Environment.UserName);

            // The menu strip above installed the WinForms context: the helper's balloon notes are posted through it.
            ui = SynchronizationContext.Current;
            helper = new LocalHelper(delegate(ToolTipIcon icon, string text)
            {
                if (ui != null) ui.Post(delegate { Notify(icon, text); }, null);
                else Notify(icon, text);
            });
            Settings hs = Settings.Load();
            helper.Start(hs != null ? hs.HelperPort : LocalHelper.DefaultPort);
        }

        protected override void ExitThreadCore()
        {
            timer.Stop();
            helper.Dispose();
            tray.Visible = false;
            tray.Dispose();
            foreach (Mutex m in claims.Values) if (m != null) m.Dispose();
            claims.Clear();
            Log.Write("agent stopped");
            base.ExitThreadCore();
        }

        void Stop()
        {
            if (Ask("Stop the cheque printer?\n\nCheques printed to \"" + Program.QueueName + "\" will NOT come out until it runs again: open \""
                    + Program.AppName + "\" from the Start menu, or sign in to Windows again.", MessageBoxButtons.OKCancel) == DialogResult.OK)
                ExitThread();
        }

        void Tick()
        {
            if (busy) return;
            busy = true;
            try { Poll(); }
            catch (Exception ex) { Log.Write("poll failed: " + ex.Message); }
            finally { busy = false; }
        }

        void Poll()
        {
            FollowClock();
            QueueInfo qi;
            try { qi = Spooler.Info(Program.QueueName); }
            catch (Win32Exception ex)
            {
                if (ex.NativeErrorCode == Spooler.ERROR_INVALID_PRINTER_NAME)
                {
                    if (!warnedMissing) Notify(ToolTipIcon.Warning, "The printer \"" + Program.QueueName + "\" is missing, so no cheque can be printed. Open \""
                        + Program.AppName + "\" from the Start menu and press Install.");
                    warnedMissing = true;
                }
                else if (!spoolerDown)
                {
                    // The print spooler is stopped or restarting: nothing is lost, the jobs wait.
                    Log.Write("cannot read the cheque printer (is the Windows print spooler running?): " + ex.Message);
                    spoolerDown = true;
                }
                return;
            }
            if (warnedMissing) Log.Write("the cheque printer is back");
            warnedMissing = false;

            if (!qi.Paused) KeepPaused(qi);
            if (AgentTime >= nextDefaultCheck)
            {
                nextDefaultCheck = AgentTime + TimeSpan.FromSeconds(5);
                KeepNotDefault();
            }

            List<SpoolJob> jobs;
            try { jobs = Spooler.GetJobs(Program.QueueName); }
            catch (Win32Exception ex)
            {
                // Never treated as "no jobs": that would let go of the claims on jobs still being handled.
                if (!spoolerDown) Log.Write("cannot list the cheque printer's jobs (is the Windows print spooler restarting?): " + ex.Message);
                spoolerDown = true;
                return;
            }
            if (spoolerDown) Log.Write("the Windows print spooler answers again");
            spoolerDown = false;
            jobs.Sort(delegate(SpoolJob a, SpoolJob b) { return a.Id.CompareTo(b.Id); });
            var inQueue = new HashSet<string>(StringComparer.Ordinal);
            foreach (SpoolJob j in jobs) inQueue.Add(j.Key);
            ReleaseGone(inQueue);
            foreach (SpoolJob j in jobs) FirstSeen(j); // judged when first listed, whatever state it is in

            Settings s = null;
            bool loaded = false;
            var stale = new List<SpoolJob>();
            foreach (SpoolJob job in jobs)
            {
                // Still arriving, or being sent to "nul:" by a resumed queue (it is kept afterwards): look again later.
                if (job.IsGoing || job.IsSpooling || job.IsPrinting) continue;
                if (!string.Equals(job.Owner, Environment.UserName, StringComparison.OrdinalIgnoreCase)) continue;
                if (claims.ContainsKey(job.Key) || notOurs.Contains(job.Key)) continue;
                if (!Readable(job) || !Claim(job.Key)) continue;

                char state;
                if (handledHere.TryGetValue(job.Key, out state) || UserState.LoadJobs().TryGetValue(job.Key, out state))
                {
                    Leftover(job, state);
                    continue;
                }
                if (!loaded)
                {
                    s = Settings.Load();
                    loaded = true;
                }
                int maxAge = s != null && s.MaxJobAgeMinutes > 0 ? s.MaxJobAgeMinutes : 10;
                Seen first = FirstSeen(job);
                // Old by the PC clock or by the agent's own stopwatch (the PC clock may have been set back since).
                if (first.BeforeStart || (DateTime.UtcNow - job.SubmittedUtc).TotalMinutes > maxAge || (AgentTime - first.At).TotalMinutes > maxAge)
                {
                    stale.Add(job);
                    continue;
                }
                Process(job, s);
            }
            if (stale.Count > 0) Discard(stale);
        }

        /// <summary>Claims a job machine-wide; false when another agent has it.</summary>
        bool Claim(string key)
        {
            try
            {
                bool created;
                var m = new Mutex(false, @"Global\SyniqChequeJob-" + key, out created);
                if (!created)
                {
                    m.Dispose();
                    return false;
                }
                claims[key] = m;
                return true;
            }
            catch (UnauthorizedAccessException) { return false; } // claimed by an agent running elevated or as another account
            catch (Exception ex)
            {
                Log.Write("job " + key + ": cannot claim it (" + ex.Message + "), handling it anyway");
                claims[key] = null;
                return true;
            }
        }

        /// <summary>Lets go of the jobs that have left the queue (what was done with them stays recorded).</summary>
        void ReleaseGone(HashSet<string> inQueue)
        {
            var gone = new List<string>();
            foreach (string key in claims.Keys) if (!inQueue.Contains(key)) gone.Add(key);
            foreach (string key in gone)
            {
                Mutex m = claims[key];
                if (m != null) m.Dispose();
                claims.Remove(key);
            }
            notOurs.RemoveWhere(delegate(string key) { return !inQueue.Contains(key); });
            unreadableTold.RemoveWhere(delegate(string key) { return !inQueue.Contains(key); });
            var left = new List<string>();
            foreach (string key in unreadable.Keys) if (!inQueue.Contains(key)) left.Add(key);
            foreach (string key in left) unreadable.Remove(key);
            left.Clear();
            foreach (string key in seen.Keys) if (!inQueue.Contains(key)) left.Add(key);
            foreach (string key in left) seen.Remove(key);
        }

        /// <summary>The job as first listed (see the seen field): judged now if this is the first time.</summary>
        Seen FirstSeen(SpoolJob job)
        {
            Seen f;
            if (!seen.TryGetValue(job.Key, out f))
            {
                // A job is listed within a second or so of being sent, so one "sent" later than now was sent before the
                // PC clock was set back - maybe long before, while the cheque printer was not running (FollowClock
                // cannot see a change made before this agent started). Judged like a job sent before the start.
                bool sentBeforeClockSetBack = job.SubmittedUtc > DateTime.UtcNow.AddSeconds(5);
                f = new Seen { BeforeStart = job.SubmittedUtc < startedUtc.AddSeconds(-StartGraceSeconds) || sentBeforeClockSetBack, At = AgentTime };
                seen[job.Key] = f;
            }
            return f;
        }

        /// <summary>
        /// Whether this account may read the job. The spooler names a job's owner without the domain, so two accounts
        /// called the same (PC\ahmed and CORP\ahmed) both see it as theirs: only the one that sent it can read it, and
        /// the other must leave it alone - not claim it, record it, delete it or warn about it. False also after a passing
        /// spooler error (tried again on the next poll).
        /// </summary>
        bool Readable(SpoolJob job)
        {
            int error = Spooler.ProbeJob(Program.QueueName, job.Id);
            if (error == 0)
            {
                unreadable.Remove(job.Key);
                return true;
            }
            if (error == ERROR_ACCESS_DENIED)
            {
                unreadable.Remove(job.Key);
                notOurs.Add(job.Key);
                Log.Write("job " + job.Id + ": sent by another Windows account also called " + job.Owner + " - left for that account's cheque printer");
                return false;
            }
            if (error == Spooler.ERROR_INVALID_PRINTER_NAME) return false; // the job left the queue after it was listed
            // Any other error mostly passes (the spooler busy) and the job is tried again on the next poll. One that lasts
            // a minute of polls is reported once - but the job is never claimed or deleted here: it may be another account's.
            TimeSpan now = AgentTime;
            Unreadable u;
            if (!unreadable.TryGetValue(job.Key, out u))
            {
                u = new Unreadable { Since = now };
                unreadable[job.Key] = u;
                Log.Write("job " + job.Id + ": cannot open it (error " + error + "), trying again");
            }
            else if (now - u.Last > PollGap) u.Since = now; // not failing poll after poll: count again from here
            u.Last = now;
            if (now - u.Since < TimeSpan.FromMinutes(1) || !unreadableTold.Add(job.Key)) return false;

            char state;
            if (handledHere.TryGetValue(job.Key, out state) || UserState.LoadJobs().TryGetValue(job.Key, out state))
            {
                // Printed (or sent to the printer) before and still listed: never called "not printed".
                Log.Write("job " + job.Id + ": handled before (" + state + "), still listed and cannot be opened (error " + error + ")");
                return false;
            }
            // Told "NOT printed" means never printed: written down, so if the job can be read later (this session or
            // after a restart) it is removed unprinted like any handled job - the user may have printed it again.
            if (FirstSeen(job).BeforeStart)
            {
                // Sent while the cheque printer was not running: told as Discard tells it.
                Record(job, UserState.NotPrinted);
                Log.Write("job " + job.Id + " (sent " + Time(job) + "): cannot be opened (error " + error + "); sent while the cheque printer was not running - NOT printed and will not be");
                Notify(ToolTipIcon.Warning, "A cheque sent at " + Time(job) + " was NOT printed: the cheque printer was not running then. Print again only what is still needed.");
                return false;
            }
            Record(job, UserState.NotPrinted);
            Log.Write("job " + job.Id + " (sent " + Time(job) + "): still cannot be opened (error " + error + ") - NOT printed and will not be");
            Notify(ToolTipIcon.Error, "A cheque sent at " + Time(job) + " cannot be read from \"" + Program.QueueName + "\" (error " + error
                + "), so it was NOT printed and will not be. Print it again if still needed.");
            return false;
        }

        /// <summary>Writes down what was done with a job (in memory too, in case the file cannot be written).</summary>
        void Record(SpoolJob job, char state)
        {
            handledHere[job.Key] = state;
            UserState.DropOld(handledHere);
            UserState.SetJob(job.Key, state);
        }

        /// <summary>
        /// "Sent before the agent started" is judged by the PC clock. If someone sets the clock back (a wrong time zone
        /// corrected), move the start back with it, or every new cheque would look older than the agent.
        /// </summary>
        void FollowClock()
        {
            DateTime now = DateTime.UtcNow, expected = startedUtc + sinceStart.Elapsed;
            if (now >= expected - TimeSpan.FromSeconds(5)) return;
            startedUtc = now - sinceStart.Elapsed;
            if (expected - now > TimeSpan.FromMinutes(1)) Log.Write("the PC clock was set back by " + (int)(expected - now).TotalMinutes + " min");
        }

        /// <summary>A job this user's agent already handled (before a restart) and that is still in the queue: never print it again.</summary>
        void Leftover(SpoolJob job, char state)
        {
            if (!TryDelete(job)) return;
            Log.Write("job " + job.Id + ": handled before (" + state + "), removed from the queue without printing it again");
            if (state == UserState.Sending)
                Notify(ToolTipIcon.Warning, "The cheque \"" + job.Document + "\" (sent at " + Time(job) + ") was being printed when the cheque printer stopped. "
                    + "It may or may not have come out: check the printer before printing it again.");
        }

        /// <summary>Jobs sent while the agent was not running: printing them now would surprise (and the user may have printed again).</summary>
        void Discard(List<SpoolJob> stale)
        {
            var times = new List<string>();
            foreach (SpoolJob job in stale)
            {
                // Written down first: whatever becomes of the delete, an agent restart or the PC clock, it is never printed.
                Record(job, UserState.NotPrinted);
                bool removed = TryDelete(job);
                Log.Write("job " + job.Id + " (sent " + Time(job) + "): sent while the cheque printer was not running - " + (removed ? "removed, " : "") + "NOT printed");
                times.Add(Time(job));
            }
            if (times.Count == 0) return;
            Notify(ToolTipIcon.Warning, (times.Count == 1 ? "A cheque sent at " + times[0] + " was" : times.Count + " cheques sent at " + string.Join(", ", times.ToArray()) + " were")
                + " NOT printed: the cheque printer was not running then. Print again only what is still needed.");
        }

        void Process(SpoolJob job, Settings s)
        {
            byte[] spool;
            try { spool = Spooler.ReadJob(Program.QueueName, job.Id); }
            catch (Exception ex)
            {
                var w = ex as Win32Exception;
                if (w != null && w.NativeErrorCode == ERROR_ACCESS_DENIED)
                {
                    // Sent by another account with the same user name after all: let that account's agent have it.
                    notOurs.Add(job.Key);
                    Mutex m;
                    if (claims.TryGetValue(job.Key, out m) && m != null) m.Dispose();
                    claims.Remove(job.Key);
                    Log.Write("job " + job.Id + ": this account may not read it (another account called " + job.Owner + " sent it) - left for that account");
                    return;
                }
                Record(job, UserState.NotPrinted);
                TryDelete(job);
                Log.Write("job " + job.Id + ": cannot read it - " + ex.Message);
                Notify(ToolTipIcon.Error, "The cheque was NOT printed: it could not be read from \"" + Program.QueueName + "\" (" + ex.Message + ").");
                return;
            }

            // Written down before anything can reach paper: from here on a restart never prints this job again.
            Record(job, UserState.Sending);
            string summary;
            try { summary = ChequeJob.Print(spool, s, "Syniq cheque (" + job.Document + ")"); }
            catch (ChequeSendFailed f)
            {
                TryDelete(job);
                Log.Write("job " + job.Id + ": sending broke off - " + f.InnerException);
                Notify(ToolTipIcon.Error, f.Message);
                return;
            }
            catch (ChequeProblem p)
            {
                Record(job, UserState.NotPrinted);
                TryDelete(job);
                Log.Write("job " + job.Id + ": not printed - " + p.Message);
                Notify(ToolTipIcon.Error, p.Message);
                return;
            }
            catch (Exception ex)
            {
                Record(job, UserState.NotPrinted);
                TryDelete(job);
                Log.Write("job " + job.Id + ": failed - " + ex);
                Notify(ToolTipIcon.Error, "The cheque was NOT printed: " + ex.Message);
                return;
            }

            // Printed. Whatever happens now, it is never reported as "not printed" and never printed again.
            Record(job, UserState.Printed);
            string stays = TryDelete(job) ? "" : " (It is still listed in \"" + Program.QueueName + "\": do not print it again.)";
            Log.Write("job " + job.Id + ": " + summary);
            string binNote = !string.IsNullOrEmpty(s.BinDisplay) ? " (" + s.BinDisplay + ")" : "";
            Notify(ToolTipIcon.Info, "Cheque sent to " + s.Printer + binNote + ". Put the cheque leaf in the printer." + stays);
        }

        /// <summary>Removes a job from the queue; true when it is gone (also when it already was).</summary>
        static bool TryDelete(SpoolJob job)
        {
            try
            {
                Spooler.DeleteJob(Program.QueueName, job.Id);
                return true;
            }
            catch (Win32Exception ex)
            {
                if (ex.NativeErrorCode == ERROR_INVALID_PARAMETER) return true;
                Log.Write("job " + job.Id + ": cannot remove it from the queue - " + ex.Message);
                return false;
            }
            catch (Exception ex)
            {
                Log.Write("job " + job.Id + ": cannot remove it from the queue - " + ex.Message);
                return false;
            }
        }

        static string Time(SpoolJob job) { return job.SubmittedUtc.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture); }

        /// <summary>
        /// The queue stays paused. If someone resumed it, it still keeps each job after sending it to "nul:" (setup
        /// sets that), so cheques are not lost - but put the pause back if this account may.
        /// </summary>
        void KeepPaused(QueueInfo qi)
        {
            if (AgentTime < nextPauseAttempt) return;
            try
            {
                Spooler.Pause(Program.QueueName);
                if (AgentTime >= nextPausedLog) // at most every 30 min, so the log keeps the cheque history
                {
                    nextPausedLog = AgentTime + TimeSpan.FromMinutes(30);
                    Log.Write("the cheque printer had been resumed in Windows: paused it again");
                }
            }
            catch (Exception ex)
            {
                nextPauseAttempt = AgentTime + TimeSpan.FromSeconds(30);
                if (AgentTime < nextPauseWarning) return;
                nextPauseWarning = AgentTime + TimeSpan.FromMinutes(30);
                Log.Write("the cheque printer was resumed in Windows and this account cannot pause it (" + ex.Message + ")"
                    + (qi.KeepsPrintedJobs ? "; cheques still come through, the queue keeps each job" : "; cheques can get lost"));
                if (!qi.KeepsPrintedJobs)
                    Notify(ToolTipIcon.Warning, "\"" + Program.QueueName + "\" was changed in Windows, so cheques can get lost. Open \""
                        + Program.AppName + "\" from the Start menu and press Save to repair it.");
            }
        }

        /// <summary>
        /// With "Let Windows manage my default printer" on, Windows makes the last printer used the default - after a
        /// cheque, that is the cheque printer, and Word or Excel would then print onto cheques. Put the user's previous
        /// default back (remembered across restarts), or the cheques' real printer if there never was one.
        /// </summary>
        void KeepNotDefault()
        {
            try
            {
                string current = Spooler.GetDefaultPrinter();
                if (string.IsNullOrEmpty(current)) return;
                if (!string.Equals(current, Program.QueueName, StringComparison.OrdinalIgnoreCase))
                {
                    if (!string.Equals(current, lastOtherDefault, StringComparison.OrdinalIgnoreCase))
                    {
                        lastOtherDefault = current;
                        UserState.SavePreviousDefault(current);
                    }
                    return;
                }
                string back = lastOtherDefault;
                if (!Exists(back)) back = UserState.LoadPreviousDefault();
                if (!Exists(back))
                {
                    Settings s = Settings.Load();
                    back = s != null ? s.Printer : null;
                }
                if (!Exists(back)) return;
                if (Spooler.SetDefaultPrinter(back)) Log.Write("Windows had made the cheque printer the default printer; \"" + back + "\" is the default again");
            }
            catch (Exception ex) { Log.Write("default printer check failed: " + ex.Message); }
        }

        static bool Exists(string printer)
        {
            if (string.IsNullOrEmpty(printer) || string.Equals(printer, Program.QueueName, StringComparison.OrdinalIgnoreCase)) return false;
            try { return Spooler.QueueExists(printer); }
            catch (Exception) { return false; }
        }

        void PrintTest()
        {
            Settings s = Settings.Load();
            if (s == null)
            {
                Notify(ToolTipIcon.Error, "The cheque printer is not set up yet: open its settings.");
                return;
            }
            if (Ask(ChequeJob.LoadingPrompt(s), MessageBoxButtons.OKCancel) != DialogResult.OK) return;
            try
            {
                string summary = ChequeJob.Print(TestPattern.Build(s), s, "Syniq cheque alignment test");
                Log.Write("alignment test: " + summary);
                Notify(ToolTipIcon.Info, "Alignment test sent to " + s.Printer + ".");
            }
            catch (Exception ex)
            {
                Log.Write("alignment test failed: " + ex.Message);
                Notify(ToolTipIcon.Error, ex.Message);
            }
        }

        /// <summary>A question from the tray, in front of other windows.</summary>
        static DialogResult Ask(string text, MessageBoxButtons buttons)
        {
            using (var owner = new Form
            {
                TopMost = true,
                ShowInTaskbar = false,
                FormBorderStyle = FormBorderStyle.None,
                StartPosition = FormStartPosition.CenterScreen,
                Size = new System.Drawing.Size(1, 1),
                Opacity = 0,
            })
            {
                owner.Show();
                owner.Activate();
                return MessageBox.Show(owner, text, Program.AppName, buttons, MessageBoxIcon.Question);
            }
        }

        static void OpenLog()
        {
            try
            {
                if (!File.Exists(Log.FilePath)) Log.Write("log opened");
                System.Diagnostics.Process.Start(new ProcessStartInfo("notepad.exe", "\"" + Log.FilePath + "\"") { UseShellExecute = false });
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, Program.AppName); }
        }

        void Notify(ToolTipIcon icon, string text)
        {
            tray.ShowBalloonTip(8000, Program.AppName, text.Length > 250 ? text.Substring(0, 247) + "..." : text, icon);
        }
    }
}
