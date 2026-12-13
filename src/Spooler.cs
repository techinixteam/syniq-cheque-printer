using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Syniq.ChequePrinter
{
    /// <summary>One job waiting in a Windows print queue.</summary>
    internal sealed class SpoolJob
    {
        public uint Id;
        public string Owner;
        public string Document;
        public uint Status;
        public uint TotalPages;
        public DateTime SubmittedUtc;

        public bool IsSpooling { get { return (Status & Spooler.JOB_STATUS_SPOOLING) != 0; } }
        public bool IsGoing { get { return (Status & (Spooler.JOB_STATUS_DELETING | Spooler.JOB_STATUS_DELETED)) != 0; } }
        /// <summary>Being sent to the queue's port right now (only when someone resumed the queue): wait until it is kept as printed.</summary>
        public bool IsPrinting { get { return (Status & Spooler.JOB_STATUS_PRINTING) != 0; } }
        /// <summary>Identifies the job across agent restarts (job ids are reused after the spooler restarts).</summary>
        public string Key { get { return Id.ToString(System.Globalization.CultureInfo.InvariantCulture) + "-" + SubmittedUtc.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture); } }
    }

    /// <summary>A print queue's state, as GetPrinter level 2 reports it.</summary>
    internal sealed class QueueInfo
    {
        public bool Paused;
        public uint Attributes;
        public string Port;
        public string Driver;

        public bool KeepsPrintedJobs { get { return (Attributes & Spooler.PRINTER_ATTRIBUTE_KEEPPRINTEDJOBS) != 0; } }
        public bool SpoolsFirst { get { return (Attributes & Spooler.PRINTER_ATTRIBUTE_QUEUED) != 0; } }
    }

    /// <summary>
    /// The Win32 spooler calls the cheque printer needs: read a job out of a (paused) queue, delete it, keep the
    /// queue paused, and manage the paper form, the local port and the queue itself.
    /// </summary>
    internal static class Spooler
    {
        public const uint SERVER_ACCESS_ADMINISTER = 0x1;
        public const uint PRINTER_ACCESS_ADMINISTER = 0x4;
        public const uint PRINTER_ACCESS_USE = 0x8;
        public const uint PRINTER_ALL_ACCESS = 0xF000C;
        public const uint JOB_CONTROL_DELETE = 5;
        public const uint JOB_STATUS_DELETING = 0x4;
        public const uint JOB_STATUS_SPOOLING = 0x8;
        public const uint JOB_STATUS_PRINTING = 0x10;
        public const uint JOB_STATUS_DELETED = 0x100;
        public const uint PRINTER_CONTROL_PAUSE = 1;
        public const uint PRINTER_CONTROL_RESUME = 2;
        public const uint PRINTER_STATUS_PAUSED = 0x1;
        /// <summary>Start sending a job to the port only once it is completely spooled.</summary>
        public const uint PRINTER_ATTRIBUTE_QUEUED = 0x1;
        public const uint PRINTER_ATTRIBUTE_LOCAL = 0x40;
        /// <summary>Keep a job in the queue after it was sent to the port (instead of deleting it).</summary>
        public const uint PRINTER_ATTRIBUTE_KEEPPRINTEDJOBS = 0x100;
        public const int ERROR_INVALID_PRINTER_NAME = 1801;
        const int ERROR_INSUFFICIENT_BUFFER = 122;

        [StructLayout(LayoutKind.Sequential)]
        struct PRINTER_DEFAULTS { public IntPtr pDatatype; public IntPtr pDevMode; public uint DesiredAccess; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct FORM_INFO_1 { public uint Flags; public string pName; public int cx, cy, left, top, right, bottom; }

        [StructLayout(LayoutKind.Sequential)]
        struct SYSTEMTIME { public ushort wYear, wMonth, wDayOfWeek, wDay, wHour, wMinute, wSecond, wMilliseconds; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct JOB_INFO_1
        {
            public uint JobId;
            public IntPtr pPrinterName, pMachineName, pUserName, pDocument, pDatatype, pStatus;
            public uint Status, Priority, Position, TotalPages, PagesPrinted;
            public SYSTEMTIME Submitted;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct PRINTER_INFO_5
        {
            public IntPtr pPrinterName, pPortName;
            public uint Attributes, DeviceNotSelectedTimeout, TransmissionRetryTimeout;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct PRINTER_INFO_2
        {
            public string pServerName, pPrinterName, pShareName, pPortName, pDriverName, pComment, pLocation;
            public IntPtr pDevMode;
            public string pSepFile, pPrintProcessor, pDatatype, pParameters;
            public IntPtr pSecurityDescriptor;
            public uint Attributes, Priority, DefaultPriority, StartTime, UntilTime, Status, cJobs, AveragePPM;
        }

        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "OpenPrinterW")]
        static extern bool OpenPrinter(string name, out IntPtr handle, ref PRINTER_DEFAULTS defaults);
        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "OpenPrinterW")]
        static extern bool OpenPrinterNoDefaults(string name, out IntPtr handle, IntPtr defaults);
        [DllImport("winspool.drv", SetLastError = true)]
        static extern bool ClosePrinter(IntPtr handle);
        [DllImport("winspool.drv", SetLastError = true)]
        static extern bool ReadPrinter(IntPtr handle, byte[] buffer, int count, out int read);
        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "EnumJobsW")]
        static extern bool EnumJobs(IntPtr handle, uint firstJob, uint noJobs, uint level, IntPtr buffer, uint cbBuf, out uint needed, out uint returned);
        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "SetJobW")]
        static extern bool SetJob(IntPtr handle, uint jobId, uint level, IntPtr info, uint command);
        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "SetPrinterW")]
        static extern bool SetPrinter(IntPtr handle, uint level, IntPtr info, uint command);
        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetPrinterW")]
        static extern bool GetPrinter(IntPtr handle, uint level, IntPtr buffer, uint cbBuf, out uint needed);
        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "AddFormW")]
        static extern bool AddForm(IntPtr handle, uint level, ref FORM_INFO_1 form);
        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "SetFormW")]
        static extern bool SetForm(IntPtr handle, string name, uint level, ref FORM_INFO_1 form);
        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "DeleteFormW")]
        static extern bool DeleteForm(IntPtr handle, string name);
        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "EnumFormsW")]
        static extern bool EnumForms(IntPtr handle, uint level, IntPtr buffer, uint cbBuf, out uint needed, out uint returned);
        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "AddPrinterW")]
        static extern IntPtr AddPrinter(string server, uint level, ref PRINTER_INFO_2 info);
        [DllImport("winspool.drv", SetLastError = true)]
        static extern bool DeletePrinter(IntPtr handle);
        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool XcvData(IntPtr handle, string dataName, byte[] input, uint inputSize, IntPtr output, uint outputSize, out uint needed, out uint status);
        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "EnumPortsW")]
        static extern bool EnumPorts(string server, uint level, IntPtr buffer, uint cbBuf, out uint needed, out uint returned);
        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetDefaultPrinterW")]
        static extern bool GetDefaultPrinterNative(StringBuilder buffer, ref int size);
        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "SetDefaultPrinterW")]
        static extern bool SetDefaultPrinterNative(string name);

        /// <summary>The signed-in user's default printer, or null.</summary>
        public static string GetDefaultPrinter()
        {
            int size = 0;
            GetDefaultPrinterNative(null, ref size);
            if (size <= 0) return null;
            var sb = new StringBuilder(size);
            return GetDefaultPrinterNative(sb, ref size) ? sb.ToString() : null;
        }

        public static bool SetDefaultPrinter(string name) { return SetDefaultPrinterNative(name); }

        static Win32Exception LastError(string what)
        {
            int code = Marshal.GetLastWin32Error();
            return new Win32Exception(code, what + ": " + new Win32Exception(code).Message);
        }

        static IntPtr Open(string name, uint access)
        {
            IntPtr h;
            if (access == 0)
            {
                if (!OpenPrinterNoDefaults(name, out h, IntPtr.Zero)) throw LastError("Cannot open \"" + name + "\"");
                return h;
            }
            var d = new PRINTER_DEFAULTS { DesiredAccess = access };
            if (!OpenPrinter(name, out h, ref d)) throw LastError("Cannot open \"" + name + "\"");
            return h;
        }

        /// <summary>
        /// True when the queue is there, false when Windows says there is no such printer. Any other failure (the
        /// print spooler stopped or restarting ...) throws: it says nothing about the queue.
        /// </summary>
        public static bool QueueExists(string queue)
        {
            IntPtr h;
            if (OpenPrinterNoDefaults(queue, out h, IntPtr.Zero))
            {
                ClosePrinter(h);
                return true;
            }
            int code = Marshal.GetLastWin32Error();
            if (code == ERROR_INVALID_PRINTER_NAME) return false;
            throw new Win32Exception(code, "Cannot open \"" + queue + "\": " + new Win32Exception(code).Message);
        }

        // ------------------------------------------------------------------ jobs

        public static List<SpoolJob> GetJobs(string queue)
        {
            var list = new List<SpoolJob>();
            IntPtr h = Open(queue, 0);
            try
            {
                uint needed, returned;
                if (!EnumJobs(h, 0, 1000, 1, IntPtr.Zero, 0, out needed, out returned))
                {
                    // "Buffer too small" means there are jobs; anything else is a failure, never "no jobs".
                    if (Marshal.GetLastWin32Error() != ERROR_INSUFFICIENT_BUFFER) throw LastError("Cannot list the jobs of \"" + queue + "\"");
                }
                if (needed == 0) return list;
                IntPtr buf = Marshal.AllocHGlobal((int)needed);
                try
                {
                    if (!EnumJobs(h, 0, 1000, 1, buf, needed, out needed, out returned)) throw LastError("Cannot list the jobs of \"" + queue + "\"");
                    int size = Marshal.SizeOf(typeof(JOB_INFO_1));
                    for (int i = 0; i < returned; i++)
                    {
                        var ji = (JOB_INFO_1)Marshal.PtrToStructure(new IntPtr(buf.ToInt64() + (long)i * size), typeof(JOB_INFO_1));
                        var st = ji.Submitted;
                        DateTime submitted;
                        try { submitted = new DateTime(st.wYear, st.wMonth, st.wDay, st.wHour, st.wMinute, st.wSecond, st.wMilliseconds, DateTimeKind.Utc); }
                        catch (ArgumentException) { submitted = DateTime.UtcNow; }
                        list.Add(new SpoolJob
                        {
                            Id = ji.JobId,
                            Owner = Marshal.PtrToStringUni(ji.pUserName) ?? "",
                            Document = Marshal.PtrToStringUni(ji.pDocument) ?? "",
                            Status = ji.Status,
                            TotalPages = ji.TotalPages,
                            SubmittedUtc = submitted,
                        });
                    }
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            finally { ClosePrinter(h); }
            return list;
        }

        /// <summary>The job's spool data (for a queue on a v4 driver: an XPS package), read with "Queue,Job N".</summary>
        public static byte[] ReadJob(string queue, uint jobId)
        {
            IntPtr h = Open(queue + ",Job " + jobId, 0);
            try
            {
                using (var ms = new MemoryStream())
                {
                    var buf = new byte[65536];
                    int n;
                    while (true)
                    {
                        if (!ReadPrinter(h, buf, buf.Length, out n)) throw LastError("Cannot read job " + jobId);
                        if (n == 0) break;
                        ms.Write(buf, 0, n);
                    }
                    return ms.ToArray();
                }
            }
            finally { ClosePrinter(h); }
        }

        /// <summary>0 when this account can read the job's data, else the Windows error (5 = access denied: another account's job).</summary>
        public static int ProbeJob(string queue, uint jobId)
        {
            IntPtr h;
            if (!OpenPrinterNoDefaults(queue + ",Job " + jobId, out h, IntPtr.Zero)) return Failure();
            try
            {
                var one = new byte[1];
                int read;
                return ReadPrinter(h, one, 1, out read) ? 0 : Failure();
            }
            finally { ClosePrinter(h); }
        }

        static int Failure()
        {
            int e = Marshal.GetLastWin32Error();
            return e == 0 ? -1 : e;
        }

        public static void DeleteJob(string queue, uint jobId)
        {
            IntPtr h = Open(queue, 0);
            try
            {
                if (!SetJob(h, jobId, 0, IntPtr.Zero, JOB_CONTROL_DELETE)) throw LastError("Cannot delete job " + jobId);
            }
            finally { ClosePrinter(h); }
        }

        // ------------------------------------------------------------------ queue state

        static PRINTER_INFO_2 Info2(string queue)
        {
            IntPtr h = Open(queue, 0);
            try
            {
                uint needed;
                GetPrinter(h, 2, IntPtr.Zero, 0, out needed);
                if (needed == 0) throw LastError("Cannot read \"" + queue + "\"");
                IntPtr buf = Marshal.AllocHGlobal((int)needed);
                try
                {
                    if (!GetPrinter(h, 2, buf, needed, out needed)) throw LastError("Cannot read \"" + queue + "\"");
                    return (PRINTER_INFO_2)Marshal.PtrToStructure(buf, typeof(PRINTER_INFO_2));
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            finally { ClosePrinter(h); }
        }

        public static bool IsPaused(string queue) { return (Info2(queue).Status & PRINTER_STATUS_PAUSED) != 0; }

        public static string PortOf(string queue) { return Info2(queue).pPortName ?? ""; }

        public static string DriverOf(string queue) { return Info2(queue).pDriverName ?? ""; }

        /// <summary>The queue's state; throws Win32Exception (NativeErrorCode 1801 when there is no such queue).</summary>
        public static QueueInfo Info(string queue)
        {
            PRINTER_INFO_2 pi = Info2(queue);
            return new QueueInfo
            {
                Paused = (pi.Status & PRINTER_STATUS_PAUSED) != 0,
                Attributes = pi.Attributes,
                Port = pi.pPortName ?? "",
                Driver = pi.pDriverName ?? "",
            };
        }

        public static void Pause(string queue) { Control(queue, PRINTER_CONTROL_PAUSE, "pause"); }

        /// <summary>Tests only (Diag): lets a paused queue send its jobs to its port.</summary>
        public static void Resume(string queue) { Control(queue, PRINTER_CONTROL_RESUME, "resume"); }

        static void Control(string queue, uint command, string what)
        {
            IntPtr h = Open(queue, PRINTER_ACCESS_ADMINISTER);
            try
            {
                if (!SetPrinter(h, 0, IntPtr.Zero, command)) throw LastError("Cannot " + what + " \"" + queue + "\"");
            }
            finally { ClosePrinter(h); }
        }

        /// <summary>
        /// Sets the queue's attribute bits and, when port is not null, its port (PRINTER_INFO_5: no device settings or
        /// security descriptor are touched). Needs the right to manage the printer.
        /// </summary>
        public static void SetAttributesAndPort(string queue, uint set, uint clear, string port)
        {
            // GetPrinter needs the use (read) right besides the manage right.
            IntPtr h = Open(queue, PRINTER_ACCESS_ADMINISTER | PRINTER_ACCESS_USE);
            try
            {
                uint needed;
                GetPrinter(h, 5, IntPtr.Zero, 0, out needed);
                if (needed == 0) throw LastError("Cannot read \"" + queue + "\"");
                IntPtr buf = Marshal.AllocHGlobal((int)needed);
                IntPtr portPtr = IntPtr.Zero;
                try
                {
                    if (!GetPrinter(h, 5, buf, needed, out needed)) throw LastError("Cannot read \"" + queue + "\"");
                    var pi = (PRINTER_INFO_5)Marshal.PtrToStructure(buf, typeof(PRINTER_INFO_5));
                    pi.Attributes = (pi.Attributes | set) & ~clear;
                    if (port != null)
                    {
                        portPtr = Marshal.StringToHGlobalUni(port);
                        pi.pPortName = portPtr;
                    }
                    Marshal.StructureToPtr(pi, buf, false);
                    if (!SetPrinter(h, 5, buf, 0)) throw LastError("Cannot change \"" + queue + "\"");
                }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                    if (portPtr != IntPtr.Zero) Marshal.FreeHGlobal(portPtr);
                }
            }
            finally { ClosePrinter(h); }
        }

        /// <summary>Adds a local queue (it starts running: pause it). extraAttributes are set from the first moment.</summary>
        public static void AddQueue(string queue, string driver, string port, string comment, uint extraAttributes = 0)
        {
            var pi = new PRINTER_INFO_2
            {
                pPrinterName = queue,
                pPortName = port,
                pDriverName = driver,
                pComment = comment,
                pPrintProcessor = "winprint",
                pDatatype = "RAW",
                Attributes = PRINTER_ATTRIBUTE_LOCAL | extraAttributes,
            };
            IntPtr h = AddPrinter(null, 2, ref pi);
            if (h == IntPtr.Zero) throw LastError("Cannot add the printer \"" + queue + "\"");
            ClosePrinter(h);
        }

        public static void DeleteQueue(string queue)
        {
            if (!QueueExists(queue)) return;
            foreach (var j in GetJobs(queue))
            {
                try { DeleteJob(queue, j.Id); } catch (Win32Exception) { }
            }
            IntPtr h = Open(queue, PRINTER_ALL_ACCESS);
            try
            {
                if (!DeletePrinter(h)) throw LastError("Cannot remove the printer \"" + queue + "\"");
            }
            finally { ClosePrinter(h); }
        }

        // ------------------------------------------------------------------ ports

        public static bool PortExists(string port)
        {
            uint needed, returned;
            EnumPorts(null, 1, IntPtr.Zero, 0, out needed, out returned);
            if (needed == 0) return false;
            IntPtr buf = Marshal.AllocHGlobal((int)needed);
            try
            {
                if (!EnumPorts(null, 1, buf, needed, out needed, out returned)) return false;
                for (int i = 0; i < returned; i++)
                {
                    IntPtr p = Marshal.ReadIntPtr(new IntPtr(buf.ToInt64() + (long)i * IntPtr.Size));
                    if (string.Equals(Marshal.PtrToStringUni(p), port, StringComparison.OrdinalIgnoreCase)) return true;
                }
                return false;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }

        /// <summary>Adds a Local Port (e.g. "nul:") through the Local Port monitor's XcvData "AddPort".</summary>
        public static void AddLocalPort(string port)
        {
            IntPtr h = Open(",XcvMonitor Local Port", SERVER_ACCESS_ADMINISTER);
            try
            {
                byte[] name = Encoding.Unicode.GetBytes(port + "\0");
                uint needed, status;
                if (!XcvData(h, "AddPort", name, (uint)name.Length, IntPtr.Zero, 0, out needed, out status)) throw LastError("Cannot add the port " + port);
                if (status != 0 && status != 183 /* ERROR_ALREADY_EXISTS */) throw new Win32Exception((int)status, "Cannot add the port " + port + ": " + new Win32Exception((int)status).Message);
            }
            finally { ClosePrinter(h); }
        }

        // ------------------------------------------------------------------ forms (paper sizes)

        /// <summary>Creates or resizes a Windows paper form. Sizes in millimetres, as the driver sees the sheet (width across the feed).</summary>
        public static string SaveForm(string name, double widthMm, double heightMm)
        {
            IntPtr h = Open(null, SERVER_ACCESS_ADMINISTER);
            try
            {
                int w = (int)Math.Round(widthMm * 1000), t = (int)Math.Round(heightMm * 1000);
                var f = new FORM_INFO_1 { Flags = 0, pName = name, cx = w, cy = t, left = 0, top = 0, right = w, bottom = t };
                if (SetForm(h, name, 1, ref f)) return "updated";
                if (AddForm(h, 1, ref f)) return "created";
                throw LastError("Cannot save the paper size \"" + name + "\"");
            }
            finally { ClosePrinter(h); }
        }

        /// <summary>Whether Windows has a paper form of this name (the forms of the local print server).</summary>
        public static bool FormExists(string name) { return FormSizeMm(name) != null; }

        /// <summary>A Windows paper form's size in mm { width, height } as defined, or null when there is no such form.</summary>
        public static double[] FormSizeMm(string name)
        {
            IntPtr h = Open(null, 0);
            try
            {
                uint needed, returned;
                EnumForms(h, 1, IntPtr.Zero, 0, out needed, out returned);
                if (needed == 0) throw LastError("Cannot list the paper sizes");
                IntPtr buf = Marshal.AllocHGlobal((int)needed);
                try
                {
                    if (!EnumForms(h, 1, buf, needed, out needed, out returned)) throw LastError("Cannot list the paper sizes");
                    int size = Marshal.SizeOf(typeof(FORM_INFO_1));
                    for (int i = 0; i < returned; i++)
                    {
                        var fi = (FORM_INFO_1)Marshal.PtrToStructure(new IntPtr(buf.ToInt64() + (long)i * size), typeof(FORM_INFO_1));
                        if (string.Equals(fi.pName, name, StringComparison.OrdinalIgnoreCase)) return new[] { fi.cx / 1000.0, fi.cy / 1000.0 };
                    }
                    return null;
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            finally { ClosePrinter(h); }
        }

        public static bool RemoveForm(string name)
        {
            IntPtr h = Open(null, SERVER_ACCESS_ADMINISTER);
            try { return DeleteForm(h, name); }
            finally { ClosePrinter(h); }
        }
    }
}
