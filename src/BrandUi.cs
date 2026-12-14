using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Syniq.ChequePrinter
{
    /// <summary>
    /// The settings window's header band: the logo cobalt (deep to bright, as the web's sign-in hero), the white
    /// SyniQ lockup, the product name and the version. Painted, so it stays sharp at any display scaling.
    /// </summary>
    internal sealed class BrandHeader : Control
    {
        readonly string title, subtitle, version;

        public BrandHeader(string title, string subtitle, string version)
        {
            this.title = title;
            this.subtitle = subtitle;
            this.version = version;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Margin = Padding.Empty;
            TabStop = false;
            // Sized by GetPreferredSize in the window's auto-sized layout (a bare Control would get no height at all).
            AutoSize = true;
            MinimumSize = new Size(560, 76);
        }

        /// <summary>76 px tall at 100 %; as wide as the window makes it (never narrower than the logo and the name).</summary>
        public override Size GetPreferredSize(Size proposedSize)
        {
            float k = DeviceDpi / 96f;
            return new Size((int)(560 * k), (int)(76 * k));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Rectangle r = ClientRectangle;
            if (r.Width <= 0 || r.Height <= 0) return;
            float k = DeviceDpi / 96f;
            using (var bg = new LinearGradientBrush(r, Brand.CobaltDeep, Brand.CobaltBright, LinearGradientMode.Horizontal))
                g.FillRectangle(bg, r);
            // A faint, oversized mark bleeding off the right edge: the hero's watermark.
            float wmH = r.Height * 1.9f, wmW = wmH * BrandArt.MarkWidth / BrandArt.MarkHeight;
            Brand.DrawMark(g, new RectangleF(r.Right - wmW * 0.62f, r.Top - wmH * 0.28f, wmW, wmH), Color.FromArgb(22, Color.White));

            float pad = 20 * k, markH = 26 * k;
            float logoW = Brand.DrawLockup(g, pad, (r.Height - markH) / 2f, markH, Color.White);

            // A hairline, then the product's own name.
            float divX = pad + logoW + 16 * k;
            using (var pen = new Pen(Color.FromArgb(90, Brand.CobaltAccent), Math.Max(1f, k)))
                g.DrawLine(pen, divX, r.Height * 0.26f, divX, r.Height * 0.74f);
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            using (var tf = new Font("Segoe UI Semibold", 13f, FontStyle.Regular, GraphicsUnit.Point))
            using (var sf = new Font("Segoe UI", 9f, FontStyle.Regular, GraphicsUnit.Point))
            {
                float tx = divX + 16 * k;
                SizeF ts = g.MeasureString(title, tf), ss = g.MeasureString(subtitle, sf);
                float top = (r.Height - ts.Height - ss.Height + 2 * k) / 2f;
                using (var white = new SolidBrush(Color.White)) g.DrawString(title, tf, white, tx, top);
                using (var accent = new SolidBrush(Brand.CobaltAccent)) g.DrawString(subtitle, sf, accent, tx + 1 * k, top + ts.Height - 2 * k);

                SizeF vs = g.MeasureString(version, sf);
                var pill = new RectangleF(r.Right - pad - vs.Width - 12 * k, (r.Height - vs.Height - 6 * k) / 2f, vs.Width + 12 * k, vs.Height + 6 * k);
                using (GraphicsPath p = Rounded(pill, pill.Height / 2))
                using (var fill = new SolidBrush(Color.FromArgb(40, Color.White)))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.FillPath(fill, p);
                }
                using (var white = new SolidBrush(Color.White)) g.DrawString(version, sf, white, pill.X + 6 * k, pill.Y + 3 * k);
            }
        }

        internal static GraphicsPath Rounded(RectangleF r, float radius)
        {
            float d = Math.Max(0.1f, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
            var p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }

    internal enum Tone { Info, Positive, Warning, Neutral }

    /// <summary>
    /// A message on a tinted card with a coloured bar down its leading edge, the web's message-strip look: the status
    /// line (green = installed and running, amber = needs attention, cobalt = what to do next) and the setup hint.
    /// </summary>
    internal sealed class ToneLabel : Label
    {
        Tone tone;

        public ToneLabel(Tone tone)
        {
            AutoSize = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Padding = new Padding(14, 8, 12, 8);
            SetTone(tone);
        }

        public Tone Tone { get { return tone; } }

        public void SetTone(Tone t)
        {
            tone = t;
            switch (t)
            {
                case Tone.Positive: BackColor = Brand.PositiveBg; ForeColor = Brand.Positive; break;
                case Tone.Warning: BackColor = Brand.CriticalBg; ForeColor = Color.FromArgb(0x9A, 0x4A, 0x06); break;
                case Tone.Neutral: BackColor = Brand.Canvas; ForeColor = Brand.Ink2; break;
                default: BackColor = Brand.CobaltSubtle; ForeColor = Brand.CobaltDeep; break;
            }
            Invalidate();
        }

        Color Bar
        {
            get
            {
                switch (tone)
                {
                    case Tone.Positive: return Brand.Positive;
                    case Tone.Warning: return Brand.Critical;
                    case Tone.Neutral: return Brand.LineStrong;
                    default: return Brand.Cobalt;
                }
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            using (var bar = new SolidBrush(Bar))
            {
                int w = Math.Max(3, (int)Math.Round(3 * DeviceDpi / 96f));
                e.Graphics.FillRectangle(bar, 0, 0, w, Height);
            }
            base.OnPaint(e);
        }
    }

    /// <summary>The web's button styles: primary (filled cobalt), secondary (white, slate border), danger (red text).</summary>
    internal static class ButtonStyle
    {
        public static void Primary(Button b)
        {
            Base(b);
            b.BackColor = Brand.Cobalt;
            b.ForeColor = Color.White;
            b.FlatAppearance.BorderColor = Brand.Cobalt;
            b.FlatAppearance.MouseOverBackColor = Brand.CobaltHover;
            b.FlatAppearance.MouseDownBackColor = Brand.CobaltActive;
            b.Font = new Font(b.Font, FontStyle.Bold);
        }

        public static void Secondary(Button b)
        {
            Base(b);
            b.BackColor = Color.White;
            b.ForeColor = Brand.Ink;
            b.FlatAppearance.BorderColor = Brand.LineStrong;
            b.FlatAppearance.MouseOverBackColor = Brand.CobaltSubtle;
            b.FlatAppearance.MouseDownBackColor = Color.FromArgb(0xD6, 0xE6, 0xF5);
        }

        public static void Danger(Button b)
        {
            Base(b);
            b.BackColor = Color.White;
            b.ForeColor = Brand.Negative;
            b.FlatAppearance.BorderColor = Color.FromArgb(0xF1, 0xB5, 0xB5);
            b.FlatAppearance.MouseOverBackColor = Brand.NegativeBg;
            b.FlatAppearance.MouseDownBackColor = Color.FromArgb(0xFF, 0xD6, 0xD6);
        }

        static void Base(Button b)
        {
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 1;
            b.UseVisualStyleBackColor = false;
            b.Cursor = Cursors.Hand;
            b.Padding = new Padding(8, 2, 8, 2);
            b.MinimumSize = new Size(0, 32);
        }
    }
}
