using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Syniq.ChequePrinter
{
    /// <summary>
    /// THE LOCAL PRINT HELPER (2026-12-13): Syniq's Finance › Cheques › Print cheque hands the cheque to this program
    /// on the printing PC, which sends it straight to the printer over IPP - one click, no PDF tab, no print dialog.
    ///
    /// Why: the virtual-printer route needs Windows' XPS Document Writer to offer Chrome the exact 172 x 74 mm paper,
    /// and newer Windows 11 builds no longer have it - Chrome then lays the leaf on A4, turned and scaled. Here the API
    /// lays the cheque out for this PC (an A4 page, the leaf where it rides, this PC's nudge: see PdfSheet) and the
    /// printer prints it 1:1.
    ///
    ///   GET  /status  -> {ok, app, version, printer, address, ready, feed:{rotate, sheet, dx, dy}}
    ///   POST /print   -> body = the cheque PDF (Content-Type application/pdf, X-Job-Name = "cheque-PAY-...")
    ///
    /// Listens on 127.0.0.1 only (nothing on the network can reach it). Browsers send their page's Origin: only Syniq's
    /// own sites (https on syniqerp.com, a localhost dev server, and any in AllowedOrigins) are answered; any other
    /// page is refused before anything is read. The preflight answers Chrome's private-network check. A plain TCP
    /// listener, so no URL reservation (admin) is needed and Windows Firewall is not involved.
    /// </summary>
    internal sealed class LocalHelper : IDisposable
    {
        public const int DefaultPort = 47613;
        const int MaxHeaderBytes = 32 * 1024;
        const int MaxBodyBytes = 20 * 1024 * 1024;

        readonly Action<ToolTipIcon, string> notify;
        readonly object printLock = new object();
        TcpListener listener;
        Thread thread;
        volatile bool stopping;

        public LocalHelper(Action<ToolTipIcon, string> notify) { this.notify = notify; }

        /// <summary>Starts listening; false (and a log line) when the port is taken, e.g. by another Windows user's helper.</summary>
        public bool Start(int port)
        {
            try
            {
                listener = new TcpListener(IPAddress.Loopback, port);
                listener.Start();
            }
            catch (SocketException ex)
            {
                Log.Write("print helper: cannot listen on 127.0.0.1:" + port + " (" + ex.Message + ") - printing from Syniq goes through the PDF instead");
                listener = null;
                return false;
            }
            thread = new Thread(Loop) { IsBackground = true, Name = "Syniq cheque print helper" };
            thread.Start();
            Log.Write("print helper listening on 127.0.0.1:" + port);
            return true;
        }

        public void Dispose()
        {
            stopping = true;
            try { if (listener != null) listener.Stop(); } catch (Exception) { }
        }

        void Loop()
        {
            while (!stopping)
            {
                TcpClient client;
                try { client = listener.AcceptTcpClient(); }
                catch (Exception)
                {
                    if (stopping) return;
                    Thread.Sleep(200);
                    continue;
                }
                ThreadPool.QueueUserWorkItem(delegate { Serve(client); });
            }
        }

        sealed class Request
        {
            public string Method, Path;
            public readonly Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public byte[] Body = new byte[0];
            public string Header(string name) { string v; return Headers.TryGetValue(name, out v) ? v : null; }
        }

        sealed class Response
        {
            public int Code = 200;
            public string Json = "{}";
            public readonly List<KeyValuePair<string, string>> Headers = new List<KeyValuePair<string, string>>();
            public void Add(string name, string value) { Headers.Add(new KeyValuePair<string, string>(name, value)); }
        }

        void Serve(TcpClient client)
        {
            using (client)
            {
                try
                {
                    client.ReceiveTimeout = 20000;
                    client.SendTimeout = 20000;
                    NetworkStream s = client.GetStream();
                    Request r = ReadHead(s);
                    if (r == null) return;
                    Response res = Handle(r, s);
                    Write(s, res);
                }
                catch (Exception ex) { Log.Write("print helper: " + ex.Message); }
            }
        }

        /// <summary>The request line and headers (the body is read only once the origin is known to be allowed).</summary>
        static Request ReadHead(Stream s)
        {
            var head = new MemoryStream();
            int matched = 0;
            while (head.Length < MaxHeaderBytes)
            {
                int b = s.ReadByte();
                if (b < 0) return null;
                head.WriteByte((byte)b);
                matched = (b == '\r' && (matched == 0 || matched == 2)) || (b == '\n' && (matched == 1 || matched == 3)) ? matched + 1 : (b == '\r' ? 1 : 0);
                if (matched == 4) break;
            }
            if (matched != 4) return null;
            string[] lines = Encoding.ASCII.GetString(head.ToArray()).Split(new[] { "\r\n" }, StringSplitOptions.None);
            string[] first = lines[0].Split(' ');
            if (first.Length < 2) return null;
            var r = new Request { Method = first[0].ToUpperInvariant(), Path = first[1].Split('?')[0] };
            for (int i = 1; i < lines.Length; i++)
            {
                int c = lines[i].IndexOf(':');
                if (c > 0) r.Headers[lines[i].Substring(0, c).Trim()] = lines[i].Substring(c + 1).Trim();
            }
            return r;
        }

        static byte[] ReadBody(Stream s, Request r)
        {
            int length;
            if (!int.TryParse(r.Header("Content-Length") ?? "0", NumberStyles.None, CultureInfo.InvariantCulture, out length) || length < 0 || length > MaxBodyBytes)
                return null;
            var body = new byte[length];
            int got = 0;
            while (got < length)
            {
                int n = s.Read(body, got, length - got);
                if (n <= 0) return null;
                got += n;
            }
            return body;
        }

        Response Handle(Request r, Stream s)
        {
            var res = new Response();
            string origin = r.Header("Origin");
            Settings settings = Settings.Load();
            if (origin != null)
            {
                if (!OriginAllowed(origin, settings))
                {
                    Log.Write("print helper: refused a request from " + origin);
                    res.Code = 403;
                    res.Json = Obj("ok", false, "message", "This site may not use the Syniq Cheque Printer.");
                    return res;
                }
                res.Add("Access-Control-Allow-Origin", origin);
                res.Add("Vary", "Origin");
            }

            if (r.Method == "OPTIONS")
            {
                res.Code = 204;
                res.Json = null;
                res.Add("Access-Control-Allow-Methods", "GET, POST, OPTIONS");
                res.Add("Access-Control-Allow-Headers", "Content-Type, X-Job-Name");
                res.Add("Access-Control-Max-Age", "600");
                // Chrome's private-network check: a public site calling 127.0.0.1 must be allowed explicitly.
                if (r.Header("Access-Control-Request-Private-Network") != null) res.Add("Access-Control-Allow-Private-Network", "true");
                return res;
            }

            if (r.Method == "GET" && r.Path == "/status") return Status(res, settings);
            if (r.Method == "POST" && r.Path == "/print")
            {
                r.Body = ReadBody(s, r);
                if (r.Body == null)
                {
                    res.Code = 413;
                    res.Json = Obj("ok", false, "message", "The cheque could not be read (missing or too large).");
                    return res;
                }
                return Print(res, r, settings);
            }
            res.Code = 404;
            res.Json = Obj("ok", false, "message", "Not found.");
            return res;
        }

        static Response Status(Response res, Settings s)
        {
            bool ready = s != null && !string.IsNullOrEmpty(s.PrinterAddress);
            string feed = s == null ? "null" : "{\"rotate\":" + PdfSheet.RotateOf(s) + ",\"sheet\":\"a4\",\"dx\":" + Num(s.OffsetRightMm) + ",\"dy\":" + Num(s.OffsetDownMm) + "}";
            res.Json = "{\"ok\":true,\"app\":\"syniq-cheque-printer\",\"version\":" + Str(Program.Version)
                + ",\"printer\":" + Str(s == null ? "" : PrinterName(s)) + ",\"address\":" + Str(s == null ? "" : s.PrinterAddress)
                + ",\"ready\":" + (ready ? "true" : "false") + ",\"feed\":" + feed + "}";
            return res;
        }

        Response Print(Response res, Request r, Settings s)
        {
            if (s == null || string.IsNullOrEmpty(s.PrinterAddress))
            {
                res.Code = 409;
                res.Json = Obj("ok", false, "message", "No printer address is set: open Syniq Cheque Printer settings, enter the printer's address and press Save.");
                return res;
            }
            if (r.Body.Length < 5 || Encoding.ASCII.GetString(r.Body, 0, 5) != "%PDF-")
            {
                res.Code = 415;
                res.Json = Obj("ok", false, "message", "That is not a PDF.");
                return res;
            }
            string job = Clean(r.Header("X-Job-Name")) ?? "Syniq cheque";
            string printer = PrinterName(s);
            Ipp.Answer a;
            lock (printLock) // one cheque at a time: two at once would race for the leaf in the tray
            {
                try { a = Ipp.PrintPdf(s.PrinterAddress, r.Body, job, Environment.UserName); }
                catch (Exception ex)
                {
                    Log.Write("print helper: " + job + " - printer " + s.PrinterAddress + " not reached: " + ex.Message);
                    string msg = "The printer " + printer + " could not be reached (" + ex.Message + "). Check it is on and on this network.";
                    notify(ToolTipIcon.Error, "The cheque was NOT printed. " + msg);
                    res.Code = 503;
                    res.Json = Obj("ok", false, "message", msg);
                    return res;
                }
            }
            if (!a.Ok)
            {
                Log.Write("print helper: " + job + " - refused by " + s.PrinterAddress + " (IPP 0x" + a.Status.ToString("x4") + " " + a.Message + ")");
                string msg = "The printer " + printer + " refused the cheque (" + (a.Message ?? "IPP status 0x" + a.Status.ToString("x4")) + ").";
                notify(ToolTipIcon.Error, "The cheque was NOT printed. " + msg);
                res.Code = 502;
                res.Json = Obj("ok", false, "message", msg);
                return res;
            }
            Log.Write("print helper: " + job + " sent to " + s.PrinterAddress + (a.JobId.HasValue ? " (job " + a.JobId.Value + ")" : ""));
            notify(ToolTipIcon.Info, "Cheque sent to " + printer + ". It prints on the leaf in " + (string.IsNullOrEmpty(s.BinDisplay) ? "the tray" : s.BinDisplay) + ".");
            res.Json = "{\"ok\":true,\"message\":\"sent\",\"printer\":" + Str(printer) + (a.JobId.HasValue ? ",\"jobId\":" + a.JobId.Value : "") + "}";
            return res;
        }

        /// <summary>The printer as people know it: the Windows printer chosen in the settings, else its address.</summary>
        static string PrinterName(Settings s) { return !string.IsNullOrEmpty(s.Printer) ? s.Printer : Ipp.HostOf(s.PrinterAddress); }

        /// <summary>
        /// Syniq's own sites: https on syniqerp.com or any subdomain (grh.syniqerp.com is the live one), a dev server on
        /// localhost / 127.0.0.1 (any port), and whatever the settings' AllowedOrigins list adds (comma separated).
        /// </summary>
        public static bool OriginAllowed(string origin, Settings s)
        {
            Uri u;
            if (!Uri.TryCreate(origin, UriKind.Absolute, out u)) return false;
            string host = u.Host.ToLowerInvariant();
            if (u.Scheme == "https" && (host == "syniqerp.com" || host.EndsWith(".syniqerp.com", StringComparison.Ordinal))) return true;
            if (u.Scheme == "http" && (host == "localhost" || host == "127.0.0.1")) return true;
            if (s != null && !string.IsNullOrEmpty(s.AllowedOrigins))
            {
                foreach (string o in s.AllowedOrigins.Split(','))
                    if (string.Equals(o.Trim().TrimEnd('/'), origin.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        static string Clean(string v)
        {
            if (string.IsNullOrEmpty(v)) return null;
            var b = new StringBuilder();
            foreach (char c in v) if (c >= 32 && c < 127) b.Append(c);
            string t = b.ToString().Trim();
            return t.Length == 0 ? null : (t.Length > 100 ? t.Substring(0, 100) : t);
        }

        static void Write(Stream s, Response res)
        {
            byte[] body = res.Json == null ? new byte[0] : Encoding.UTF8.GetBytes(res.Json);
            var h = new StringBuilder();
            h.Append("HTTP/1.1 ").Append(res.Code).Append(' ').Append(Reason(res.Code)).Append("\r\n");
            if (res.Json != null) h.Append("Content-Type: application/json; charset=utf-8\r\n");
            h.Append("Content-Length: ").Append(body.Length).Append("\r\n");
            h.Append("Cache-Control: no-store\r\nConnection: close\r\n");
            foreach (var kv in res.Headers) h.Append(kv.Key).Append(": ").Append(kv.Value).Append("\r\n");
            h.Append("\r\n");
            byte[] head = Encoding.ASCII.GetBytes(h.ToString());
            s.Write(head, 0, head.Length);
            s.Write(body, 0, body.Length);
            s.Flush();
        }

        static string Reason(int code)
        {
            switch (code)
            {
                case 200: return "OK";
                case 204: return "No Content";
                case 403: return "Forbidden";
                case 404: return "Not Found";
                case 409: return "Conflict";
                case 413: return "Payload Too Large";
                case 415: return "Unsupported Media Type";
                case 502: return "Bad Gateway";
                case 503: return "Service Unavailable";
                default: return "Error";
            }
        }

        static string Obj(string k1, bool v1, string k2, string v2) { return "{" + Str(k1) + ":" + (v1 ? "true" : "false") + "," + Str(k2) + ":" + Str(v2) + "}"; }

        static string Num(double v) { return v.ToString("0.###", CultureInfo.InvariantCulture); }

        static string Str(string v)
        {
            var b = new StringBuilder("\"");
            foreach (char c in v ?? "")
            {
                if (c == '"' || c == '\\') b.Append('\\').Append(c);
                else if (c < 32) b.Append("\\u").Append(((int)c).ToString("x4"));
                else b.Append(c);
            }
            return b.Append('"').ToString();
        }
    }
}
