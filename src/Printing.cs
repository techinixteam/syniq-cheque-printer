using System;
using System.Globalization;
using System.IO;
using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Documents.Serialization;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Xps;
using System.Windows.Xps.Packaging;

namespace Syniq.ChequePrinter
{
    /// <summary>A problem worth telling the user in plain words (wrong paper size, not set up ...).</summary>
    internal sealed class ChequeProblem : Exception
    {
        public ChequeProblem(string message) : base(message) { }
    }

    /// <summary>Sending to the real printer broke off part-way: some of the cheque may have reached it, so it is not "not printed".</summary>
    internal sealed class ChequeSendFailed : Exception
    {
        public ChequeSendFailed(string message, Exception inner) : base(message, inner) { }
    }

    internal static class ChequeJob
    {
        /// <summary>
        /// Prints a leaf-sized XPS package (a captured cheque, or the alignment test) on the real printer from the
        /// settings. Must run on an STA thread (WPF). Returns a one-line summary for the log.
        /// </summary>
        public static string Print(byte[] leafPackage, Settings s, string jobName)
        {
            if (s == null || string.IsNullOrEmpty(s.Printer))
                throw new ChequeProblem("The cheque printer is not set up yet: open \"Syniq Cheque Printer\" settings and choose the printer.");
            if (string.Equals(s.Printer, Program.QueueName, StringComparison.OrdinalIgnoreCase))
                throw new ChequeProblem("The cheque printer cannot print to itself: choose the real printer in its settings.");

            PrintQueue queue;
            try { queue = Queues.Open(s.Printer); }
            catch (Exception ex) { throw new ChequeProblem("The printer \"" + s.Printer + "\" was not found (" + ex.Message + "). Choose the printer again in Syniq Cheque Printer settings."); }
            using (queue)
            {
                PrinterCaps caps = PrinterCaps.Read(s.Printer);
                PrintTicket ticket = Tickets.Validated(queue, caps, s);
                string fix;
                string changed = Tickets.Check(ticket, caps, s, out fix);
                if (changed != null)
                    throw new ChequeProblem("The printer \"" + s.Printer + "\" would not print the cheque as set (" + changed + "), so nothing was printed. " + fix);
                Layout layout = Layout.For(ticket, s);
                XpsLeaf.Result r = XpsLeaf.Rewrite(leafPackage, layout);
                if (r.Problem != null) throw new ChequeProblem(r.Problem);
                Send(r.Package, queue, ticket, jobName, s.Printer);
                string notes = r.Notes.Count > 0 ? " (" + string.Join("; ", r.Notes.ToArray()) + ")" : "";
                return r.Pages + " page(s) to \"" + s.Printer + "\": " + layout.Describe() + notes;
            }
        }

        static string Mm(double v) { return v.ToString("0.#", CultureInfo.InvariantCulture); }

        /// <summary>What to load, and where, before the alignment test (asked before it prints).</summary>
        public static string LoadingPrompt(Settings s)
        {
            string where = string.IsNullOrEmpty(s.BinDisplay) ? s.Printer : s.Printer + ", " + s.BinDisplay;
            string edge = s.Landscape
                ? "short edge first (the " + Mm(s.LeafHeightMm) + " mm side goes in first)"
                : "long edge first (the " + Mm(s.LeafWidthMm) + " mm side goes in first)";
            return "Put plain paper cut to the cheque size (" + Mm(s.LeafWidthMm) + " x " + Mm(s.LeafHeightMm) + " mm), or a cancelled cheque, in "
                + where + ", " + edge + ", between the guides.\n\nPrint the alignment test now?";
        }

        static void Send(byte[] package, PrintQueue queue, PrintTicket ticket, string jobName, string printer)
        {
            string tmp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "syniq-cheque-" + Guid.NewGuid().ToString("N") + ".xps");
            File.WriteAllBytes(tmp, package);
            try
            {
                using (var doc = new XpsDocument(tmp, FileAccess.Read))
                {
                    FixedDocumentSequence fds = doc.GetFixedDocumentSequence();
                    if (fds == null) throw new ChequeProblem("The cheque could not be read back.");
                    queue.CurrentJobSettings.Description = jobName;
                    XpsDocumentWriter writer = PrintQueue.CreateXpsDocumentWriter(queue);
                    // The same validated ticket on the job, the document and every page, so no level can fall back to
                    // the printer's own defaults (Letter, auto-select tray) on any driver.
                    writer.WritingPrintTicketRequired += delegate(object sender, WritingPrintTicketRequiredEventArgs e) { e.CurrentPrintTicket = ticket; };
                    try { writer.Write(fds); }
                    catch (Exception ex)
                    {
                        throw new ChequeSendFailed("Sending the cheque to \"" + printer + "\" broke off (" + ex.Message + "). Part of it may have reached "
                            + "the printer: check the printer and its queue before printing it again.", ex);
                    }
                }
            }
            finally
            {
                try { File.Delete(tmp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
    }

    /// <summary>
    /// The alignment test: the lines the Al Rajhi leaf has printed on it, drawn where they are on the leaf. Printed
    /// on plain paper and held against a real leaf (or printed on a cancelled leaf), it shows how far to adjust.
    /// </summary>
    internal static class TestPattern
    {
        static double Mm(double v) { return Layout.Mm(v); }

        public static byte[] Build(Settings s)
        {
            double W = Mm(s.LeafWidthMm), H = Mm(s.LeafHeightMm);
            var page = new FixedPage { Width = W, Height = H };

            // The leaf's edge, dashed (the printer cannot reach the outer few millimetres, so parts may be missing).
            var edge = new Rectangle { Width = W - Mm(0.6), Height = H - Mm(0.6), Stroke = Brushes.Black, StrokeThickness = Mm(0.15), StrokeDashArray = new DoubleCollection(new double[] { 6, 4 }) };
            Place(page, edge, Mm(0.3), Mm(0.3));

            bool alRajhi = Math.Abs(s.LeafWidthMm - 172) < 1.5 && Math.Abs(s.LeafHeightMm - 74) < 1.5;
            if (alRajhi)
            {
                Rule(page, 137.8, 162.0, 6.7, "date");
                Rule(page, 141.6, 162.0, 12.4, "place");
                Rule(page, 27.0, 135.5, 28.2, "pay to");
                Rule(page, 21.0, 108.0, 36.3, "amount in words");
                Rule(page, 4.0, 120.0, 45.1, "amount, line 2");
                var box = new Rectangle { Width = Mm(168.9 - 122.4), Height = Mm(40.6 - 32.6), Stroke = Brushes.Black, StrokeThickness = Mm(0.2) };
                Place(page, box, Mm(122.4), Mm(32.6));
                Label(page, "riyal box", 124.0, 30.0);
            }
            else
            {
                // Another bank's leaf: a centre cross and 10 mm corner marks.
                Cross(page, s.LeafWidthMm / 2, s.LeafHeightMm / 2);
                Cross(page, 10, 10);
                Cross(page, s.LeafWidthMm - 10, s.LeafHeightMm - 10);
            }

            string line1 = "SYNIQ ALIGNMENT TEST - the printed lines must sit exactly on the cheque's own lines.";
            string line2 = string.Format(CultureInfo.InvariantCulture, "Adjustment now: right {0:+0.0;-0.0;0.0} mm, down {1:+0.0;-0.0;0.0} mm.  Printer: {2}",
                s.OffsetRightMm, s.OffsetDownMm, s.Printer);
            Mark(page, 22.0, s.LeafHeightMm * 0.70 + 0.2, 3.2);
            Label(page, line1, 30.0, s.LeafHeightMm * 0.70, 7.5);
            Label(page, line2, 30.0, s.LeafHeightMm * 0.70 + 3.6, 6.5);

            page.Measure(new Size(W, H));
            page.Arrange(new Rect(0, 0, W, H));
            page.UpdateLayout();

            var fd = new FixedDocument();
            fd.DocumentPaginator.PageSize = new Size(W, H);
            var pc = new PageContent();
            ((IAddChild)pc).AddChild(page);
            fd.Pages.Add(pc);

            string tmp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "syniq-cheque-test-" + Guid.NewGuid().ToString("N") + ".xps");
            try
            {
                using (var x = new XpsDocument(tmp, FileAccess.ReadWrite))
                {
                    XpsDocument.CreateXpsDocumentWriter(x).Write(fd);
                }
                return File.ReadAllBytes(tmp);
            }
            finally
            {
                try { File.Delete(tmp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        static void Place(FixedPage page, UIElement e, double left, double top)
        {
            FixedPage.SetLeft(e, left);
            FixedPage.SetTop(e, top);
            page.Children.Add(e);
        }

        static void Rule(FixedPage page, double x1, double x2, double y, string label)
        {
            var line = new Line { X1 = 0, Y1 = 0, X2 = Mm(x2 - x1), Y2 = 0, Stroke = Brushes.Black, StrokeThickness = Mm(0.2) };
            Place(page, line, Mm(x1), Mm(y));
            // Little end ticks make a sideways shift easy to read.
            Place(page, new Line { X1 = 0, Y1 = 0, X2 = 0, Y2 = Mm(2), Stroke = Brushes.Black, StrokeThickness = Mm(0.2) }, Mm(x1), Mm(y - 1));
            Place(page, new Line { X1 = 0, Y1 = 0, X2 = 0, Y2 = Mm(2), Stroke = Brushes.Black, StrokeThickness = Mm(0.2) }, Mm(x2), Mm(y - 1));
            Label(page, label, x1 + 0.8, y - 3.0);
        }

        /// <summary>The SyniQ mark (src/BrandArt.cs), in black, <paramref name="heightMm"/> tall, its top-left at (x, y).</summary>
        static void Mark(FixedPage page, double xMm, double yMm, double heightMm)
        {
            double h = Mm(heightMm), w = h * BrandArt.MarkWidth / BrandArt.MarkHeight;
            var mark = new System.Windows.Shapes.Path { Data = Geometry.Parse("F0 " + BrandArt.MarkPath), Fill = Brushes.Black, Stretch = Stretch.Uniform, Width = w, Height = h };
            Place(page, mark, Mm(xMm), Mm(yMm));
        }

        static void Cross(FixedPage page, double x, double y)
        {
            Place(page, new Line { X1 = 0, Y1 = 0, X2 = Mm(10), Y2 = 0, Stroke = Brushes.Black, StrokeThickness = Mm(0.2) }, Mm(x - 5), Mm(y));
            Place(page, new Line { X1 = 0, Y1 = 0, X2 = 0, Y2 = Mm(10), Stroke = Brushes.Black, StrokeThickness = Mm(0.2) }, Mm(x), Mm(y - 5));
        }

        static void Label(FixedPage page, string text, double xMm, double yMm, double pt = 6)
        {
            var tb = new TextBlock { Text = text, FontFamily = new FontFamily("Arial"), FontSize = pt * 96.0 / 72.0, Foreground = Brushes.Black };
            Place(page, tb, Mm(xMm), Mm(yMm));
        }
    }
}
