using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;

namespace Syniq.ChequePrinter
{
    /// <summary>
    /// IPP Print-Job: a PDF straight to a network printer, no Windows driver in between (2026-12-13). The same framing
    /// as syniq-server/src/common/print/ipp.ts - the path proven by test prints on the HP LaserJet M1536dnf: the printer
    /// lays a PDF page 1:1, so the cheque lands where the page puts it. IPP rather than raw 9100 because IPP answers:
    /// a printer that cannot read PDF, or refuses the job, says so instead of swallowing the bytes.
    /// </summary>
    internal static class Ipp
    {
        internal sealed class Answer
        {
            /// <summary>0x0000-0x00FF: accepted (0x0001 / 0x0002 = accepted with an attribute ignored or substituted).</summary>
            public bool Ok;
            public int Status;
            public int? JobId;
            public string Message;
        }

        /// <summary>
        /// The printer as configured ("192.168.110.236", "ipp://host:631/ipp/print", "http://host/ipp") as the HTTP
        /// address to post to and the ipp:// URI the request names. Defaults: port 631, path /ipp/print.
        /// </summary>
        public static void Target(string configured, out Uri http, out string ippUri)
        {
            string c = (configured ?? "").Trim();
            if (c.Length == 0) throw new ArgumentException("No printer address is set.");
            if (c.IndexOf("://", StringComparison.Ordinal) < 0) c = "ipp://" + c;
            var u = new Uri(c.StartsWith("ipps://", StringComparison.OrdinalIgnoreCase) || c.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                ? "https://" + c.Substring(c.IndexOf("://", StringComparison.Ordinal) + 3)
                : "http://" + c.Substring(c.IndexOf("://", StringComparison.Ordinal) + 3));
            int port = u.IsDefaultPort ? 631 : u.Port;
            string path = string.IsNullOrEmpty(u.AbsolutePath) || u.AbsolutePath == "/" ? "/ipp/print" : u.AbsolutePath;
            http = new UriBuilder(u.Scheme, u.Host, port, path).Uri;
            ippUri = "ipp://" + u.Host + ":" + port + path;
        }

        /// <summary>The printer's host, for messages.</summary>
        public static string HostOf(string configured)
        {
            try
            {
                Uri http;
                string ipp;
                Target(configured, out http, out ipp);
                return http.Host;
            }
            catch (Exception) { return configured; }
        }

        static void Attr(Stream s, byte tag, string name, string value)
        {
            byte[] n = Encoding.UTF8.GetBytes(name), v = Encoding.UTF8.GetBytes(value);
            s.WriteByte(tag);
            s.WriteByte((byte)(n.Length >> 8)); s.WriteByte((byte)n.Length);
            s.Write(n, 0, n.Length);
            s.WriteByte((byte)(v.Length >> 8)); s.WriteByte((byte)v.Length);
            s.Write(v, 0, v.Length);
        }

        public static byte[] EncodePrintJob(string printerUri, byte[] document, string jobName, string userName)
        {
            using (var ms = new MemoryStream(document.Length + 512))
            {
                ms.Write(new byte[] { 0x01, 0x01, 0x00, 0x02, 0, 0, 0, 1 }, 0, 8); // IPP/1.1, Print-Job, request id 1
                ms.WriteByte(0x01); // operation attributes
                Attr(ms, 0x47, "attributes-charset", "utf-8");
                Attr(ms, 0x48, "attributes-natural-language", "en");
                Attr(ms, 0x45, "printer-uri", printerUri);
                Attr(ms, 0x42, "requesting-user-name", Trim(userName, 255));
                Attr(ms, 0x42, "job-name", Trim(jobName, 255));
                Attr(ms, 0x49, "document-format", "application/pdf");
                ms.WriteByte(0x03); // end of attributes
                ms.Write(document, 0, document.Length);
                return ms.ToArray();
            }
        }

        static string Trim(string s, int max) { s = s ?? ""; return s.Length > max ? s.Substring(0, max) : s; }

        public static Answer Parse(byte[] b)
        {
            var a = new Answer { Status = -1 };
            if (b == null || b.Length < 8) { a.Message = "not an IPP answer"; return a; }
            a.Status = (b[2] << 8) | b[3];
            int o = 8;
            while (o < b.Length)
            {
                byte tag = b[o++];
                if (tag == 0x03) break;
                if (tag < 0x10) continue; // a group delimiter
                if (o + 2 > b.Length) break;
                int nl = (b[o] << 8) | b[o + 1]; o += 2;
                if (o + nl + 2 > b.Length) break;
                string name = Encoding.UTF8.GetString(b, o, nl); o += nl;
                int vl = (b[o] << 8) | b[o + 1]; o += 2;
                if (o + vl > b.Length) break;
                if (name == "job-id" && (tag == 0x21 || tag == 0x23) && vl == 4) a.JobId = (b[o] << 24) | (b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3];
                if (name == "status-message" && tag == 0x41) a.Message = Encoding.UTF8.GetString(b, o, vl);
                o += vl;
            }
            a.Ok = a.Status >= 0 && a.Status < 0x0100;
            return a;
        }

        /// <summary>
        /// Sends one PDF. Returns the printer's answer (Ok = false: it refused, with its reason); throws WebException /
        /// IOException when the printer cannot be reached at all.
        /// </summary>
        public static Answer PrintPdf(string configured, byte[] pdf, string jobName, string userName, int timeoutMs = 20000)
        {
            Uri http;
            string ippUri;
            Target(configured, out http, out ippUri);
            byte[] body = EncodePrintJob(ippUri, pdf, jobName, userName);
            var req = (HttpWebRequest)WebRequest.Create(http);
            req.Method = "POST";
            req.ContentType = "application/ipp";
            req.ContentLength = body.Length;
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.KeepAlive = false;
            req.Proxy = null; // a printer on the office LAN: never through a proxy
            // .NET sends "Expect: 100-continue" on every POST by default; the HP LaserJet M1536dnf's IPP server answers
            // that with HTTP 500 (measured 2026-12-13: same request, 500 with it, 200 without). Printers never need it.
            req.ServicePoint.Expect100Continue = false;
            using (Stream s = req.GetRequestStream()) s.Write(body, 0, body.Length);
            try
            {
                using (var res = (HttpWebResponse)req.GetResponse())
                using (Stream rs = res.GetResponseStream())
                using (var ms = new MemoryStream())
                {
                    rs.CopyTo(ms);
                    return Parse(ms.ToArray());
                }
            }
            catch (WebException ex)
            {
                // Reached, but it answered with an HTTP error: a refusal, not "cannot be reached".
                var res = ex.Response as HttpWebResponse;
                if (res == null) throw;
                using (res) return new Answer { Ok = false, Status = -1, Message = "the printer answered HTTP " + (int)res.StatusCode + " " + res.StatusDescription };
            }
        }
    }
}
