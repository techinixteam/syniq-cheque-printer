using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Syniq.ChequePrinter
{
    /// <summary>
    /// How the helper lays a cheque out for its printer (2026-12-13), and the alignment test drawn the same way.
    ///
    /// The layout is the API's (`chequePage` in syniq-server/src/modules/finance/accounts-payable/payment/cheque-pdf.ts):
    /// an A4 page, the leaf drawn where it rides through the printer - centred across the 210 mm paper path, its leading
    /// end at the top. `Rotate` 270 = the leaf goes in short side first, its RIGHT end (the date / signature end)
    /// leading - Windows' own landscape convention, and what the HP LaserJet M1536dnf needed; 0 = long side first, flat.
    /// The offset moves everything along the LEAF (+x to its right end, +y down), whatever the rotation. Keep the two
    /// in step: the cheque the API draws and the test drawn here must land on the same spot.
    /// </summary>
    internal static class PdfSheet
    {
        public const double A4W = 595.2756, A4H = 841.8898; // points

        static double Pt(double mm) { return mm * 72.0 / 25.4; }

        /// <summary>Which way the settings feed the leaf, as the API's `rotate`: short edge first = 270, long edge first = 0.</summary>
        public static int RotateOf(Settings s) { return s.Landscape ? 270 : 0; }

        /// <summary>
        /// The leaf -> page matrix [a b c d e f] in a y-down page (pdfkit's convention, points): page X = a x + c y + e,
        /// page Y = b x + d y + f, with (x, y) a point on the leaf (points from its top-left corner).
        /// </summary>
        public static double[] LeafToPage(Settings s)
        {
            double W = Pt(s.LeafWidthMm), H = Pt(s.LeafHeightMm), dx = Pt(s.OffsetRightMm), dy = Pt(s.OffsetDownMm);
            int rotate = RotateOf(s);
            double leafAcross = rotate == 0 ? W : H;
            double ox = (A4W - leafAcross) / 2;
            if (rotate == 270) return new[] { 0, -1, 1, 0, ox + dy, W - dx };
            return new[] { 1, 0, 0, 1, ox + dx, dy };
        }

        /// <summary>The alignment test on the A4 sheet: the leaf's own lines, drawn where the cheque's text will land.</summary>
        public static byte[] AlignmentTest(Settings s)
        {
            double[] m = LeafToPage(s);
            var c = new StringBuilder();
            // To PDF's y-up page: [a, -b, c, -d, e, H - f]; everything below is drawn in leaf points, y down.
            c.Append("q ").Append(N(m[0])).Append(' ').Append(N(-m[1])).Append(' ').Append(N(m[2])).Append(' ').Append(N(-m[3])).Append(' ')
             .Append(N(m[4])).Append(' ').Append(N(A4H - m[5])).Append(" cm\n");
            c.Append("0 0 0 RG 0 0 0 rg 0.6 w\n");

            // The leaf's edge, dashed (the outer few millimetres may be outside what the printer reaches).
            c.Append("q [3 2] 0 d 0.4 w ").Append(N(Pt(0.3))).Append(' ').Append(N(Pt(0.3))).Append(' ')
             .Append(N(Pt(s.LeafWidthMm - 0.6))).Append(' ').Append(N(Pt(s.LeafHeightMm - 0.6))).Append(" re S Q\n");

            bool alRajhi = Math.Abs(s.LeafWidthMm - 172) < 1.5 && Math.Abs(s.LeafHeightMm - 74) < 1.5;
            if (alRajhi)
            {
                // The same rules as the XPS test pattern (Printing.cs TestPattern) and the API's CHEQUE_FIELDS.
                Rule(c, 137.8, 162.0, 6.7, "date");
                Rule(c, 141.6, 162.0, 12.4, "place");
                Rule(c, 27.0, 135.5, 28.2, "pay to");
                Rule(c, 21.0, 108.0, 36.3, "amount in words");
                Rule(c, 4.0, 120.0, 45.1, "amount, line 2");
                c.Append(N(Pt(122.4))).Append(' ').Append(N(Pt(32.6))).Append(' ').Append(N(Pt(168.9 - 122.4))).Append(' ').Append(N(Pt(40.6 - 32.6))).Append(" re S\n");
                Text(c, "riyal box", 124.0, 31.2, 6);
            }
            else
            {
                Cross(c, s.LeafWidthMm / 2, s.LeafHeightMm / 2);
                Cross(c, 10, 10);
                Cross(c, s.LeafWidthMm - 10, s.LeafHeightMm - 10);
            }
            Text(c, "SYNIQ ALIGNMENT TEST - the printed lines must sit exactly on the cheque's own lines.", 30.0, s.LeafHeightMm * 0.70 + 2.6, 7.5);
            Text(c, string.Format(CultureInfo.InvariantCulture, "Adjustment now: right {0:+0.0;-0.0;0.0} mm, down {1:+0.0;-0.0;0.0} mm.  Printer: {2}",
                s.OffsetRightMm, s.OffsetDownMm, string.IsNullOrEmpty(s.PrinterAddress) ? s.Printer : s.PrinterAddress), 30.0, s.LeafHeightMm * 0.70 + 6.2, 6.5);
            c.Append("Q\n");
            return Document(c.ToString());
        }

        static void Rule(StringBuilder c, double x1, double x2, double y, string label)
        {
            c.Append(N(Pt(x1))).Append(' ').Append(N(Pt(y))).Append(" m ").Append(N(Pt(x2))).Append(' ').Append(N(Pt(y))).Append(" l S\n");
            // Little end ticks make a sideways shift easy to read.
            c.Append(N(Pt(x1))).Append(' ').Append(N(Pt(y - 1))).Append(" m ").Append(N(Pt(x1))).Append(' ').Append(N(Pt(y + 1))).Append(" l S\n");
            c.Append(N(Pt(x2))).Append(' ').Append(N(Pt(y - 1))).Append(" m ").Append(N(Pt(x2))).Append(' ').Append(N(Pt(y + 1))).Append(" l S\n");
            Text(c, label, x1 + 0.8, y - 1.2, 6);
        }

        static void Cross(StringBuilder c, double x, double y)
        {
            c.Append(N(Pt(x - 5))).Append(' ').Append(N(Pt(y))).Append(" m ").Append(N(Pt(x + 5))).Append(' ').Append(N(Pt(y))).Append(" l S\n");
            c.Append(N(Pt(x))).Append(' ').Append(N(Pt(y - 5))).Append(" m ").Append(N(Pt(x))).Append(' ').Append(N(Pt(y + 5))).Append(" l S\n");
        }

        /// <summary>Text with its baseline at (x, y) mm on the leaf; the -1 in the text matrix keeps it upright in the y-down leaf space.</summary>
        static void Text(StringBuilder c, string text, double xMm, double baseMm, double pt)
        {
            c.Append("BT /F1 ").Append(N(pt)).Append(" Tf 1 0 0 -1 ").Append(N(Pt(xMm))).Append(' ').Append(N(Pt(baseMm))).Append(" Tm (")
             .Append(Escape(text)).Append(") Tj ET\n");
        }

        static string Escape(string s)
        {
            var b = new StringBuilder();
            foreach (char ch in s)
            {
                if (ch == '\\' || ch == '(' || ch == ')') b.Append('\\');
                b.Append(ch < 32 || ch > 126 ? '?' : ch);
            }
            return b.ToString();
        }

        static string N(double v) { return v.ToString("0.###", CultureInfo.InvariantCulture); }

        /// <summary>One A4 page with the given content stream and Helvetica (a standard font: nothing to embed).</summary>
        static byte[] Document(string content)
        {
            byte[] stream = Encoding.ASCII.GetBytes(content);
            var objects = new List<byte[]>
            {
                Encoding.ASCII.GetBytes("<< /Type /Catalog /Pages 2 0 R >>"),
                Encoding.ASCII.GetBytes("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
                Encoding.ASCII.GetBytes("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 " + N(A4W) + " " + N(A4H) + "] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>"),
                null, // the content stream, below
                Encoding.ASCII.GetBytes("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>"),
            };
            using (var ms = new MemoryStream())
            {
                Write(ms, "%PDF-1.4\n%âãÏÓ\n");
                var offsets = new long[objects.Count];
                for (int i = 0; i < objects.Count; i++)
                {
                    offsets[i] = ms.Position;
                    Write(ms, (i + 1) + " 0 obj\n");
                    if (i == 3)
                    {
                        Write(ms, "<< /Length " + stream.Length + " >>\nstream\n");
                        ms.Write(stream, 0, stream.Length);
                        Write(ms, "\nendstream");
                    }
                    else ms.Write(objects[i], 0, objects[i].Length);
                    Write(ms, "\nendobj\n");
                }
                long xref = ms.Position;
                Write(ms, "xref\n0 " + (objects.Count + 1) + "\n0000000000 65535 f \n");
                foreach (long o in offsets) Write(ms, o.ToString("0000000000", CultureInfo.InvariantCulture) + " 00000 n \n");
                Write(ms, "trailer\n<< /Size " + (objects.Count + 1) + " /Root 1 0 R >>\nstartxref\n" + xref + "\n%%EOF\n");
                return ms.ToArray();
            }
        }

        static void Write(Stream s, string text)
        {
            byte[] b = Encoding.GetEncoding(28591).GetBytes(text); // Latin-1: the binary comment's bytes as written
            s.Write(b, 0, b.Length);
        }
    }
}
