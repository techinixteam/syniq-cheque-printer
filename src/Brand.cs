using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;

namespace Syniq.ChequePrinter
{
    /// <summary>
    /// The SyniQ look, as the web app has it (syniq-web/src/styles/globals.css): the logo cobalt ramp for anything
    /// that carries the mark, Slate for text and lines. Shared by the program and by tools/MakeIcon.cs.
    /// </summary>
    internal static class Brand
    {
        // The logo ramp: --color-logo-*.
        public static readonly Color Cobalt = Color.FromArgb(0x0A, 0x66, 0xB3);
        public static readonly Color CobaltHover = Color.FromArgb(0x08, 0x57, 0x9A);
        public static readonly Color CobaltActive = Color.FromArgb(0x07, 0x4A, 0x83);
        public static readonly Color CobaltDeep = Color.FromArgb(0x06, 0x3B, 0x6A);
        public static readonly Color CobaltBright = Color.FromArgb(0x14, 0x70, 0xBD);
        public static readonly Color CobaltSubtle = Color.FromArgb(0xE8, 0xF1, 0xFA);
        public static readonly Color CobaltAccent = Color.FromArgb(0x9F, 0xD2, 0xFF);

        // Slate: --color-ink, -ink-2, -ink-3, -line, -line-strong, -canvas.
        public static readonly Color Ink = Color.FromArgb(0x0F, 0x17, 0x2A);
        public static readonly Color Ink2 = Color.FromArgb(0x47, 0x55, 0x69);
        public static readonly Color Ink3 = Color.FromArgb(0x94, 0xA3, 0xB8);
        public static readonly Color Line = Color.FromArgb(0xE2, 0xE8, 0xF0);
        public static readonly Color LineStrong = Color.FromArgb(0xCB, 0xD5, 0xE1);
        public static readonly Color Canvas = Color.FromArgb(0xF8, 0xFA, 0xFC);

        // States: --color-positive / -critical / -negative and their backgrounds.
        public static readonly Color Positive = Color.FromArgb(0x10, 0x7E, 0x3E);
        public static readonly Color PositiveBg = Color.FromArgb(0xEB, 0xF5, 0xEB);
        public static readonly Color Critical = Color.FromArgb(0xE9, 0x73, 0x0C);
        public static readonly Color CriticalBg = Color.FromArgb(0xFE, 0xF7, 0xF1);
        public static readonly Color Negative = Color.FromArgb(0xBB, 0x00, 0x00);
        public static readonly Color NegativeBg = Color.FromArgb(0xFF, 0xEB, 0xEB);

        /// <summary>The mark, in its own units (BrandArt.MarkWidth x MarkHeight). Built once; callers transform a clone.</summary>
        public static GraphicsPath MarkPath() { return Parse(BrandArt.MarkPath); }

        public static GraphicsPath WordmarkPath() { return Parse(BrandArt.WordmarkPath); }

        /// <summary>
        /// Draws the mark filling <paramref name="box"/> as far as its shape allows, centred (the artwork keeps its
        /// proportions: about 1.59 : 1).
        /// </summary>
        public static void DrawMark(Graphics g, RectangleF box, Color color)
        {
            Fill(g, MarkPath(), BrandArt.MarkWidth, BrandArt.MarkHeight, box, color);
        }

        public static void DrawWordmark(Graphics g, RectangleF box, Color color)
        {
            Fill(g, WordmarkPath(), BrandArt.WordmarkWidth, BrandArt.WordmarkHeight, box, color);
        }

        /// <summary>
        /// The horizontal lockup the web's header uses: the mark, then the wordmark at 5/8 of the mark's height, a
        /// gap of 0.31 mark-heights between. Drawn from (x, y) at the given mark height; returns the width used.
        /// </summary>
        public static float DrawLockup(Graphics g, float x, float y, float markHeight, Color color)
        {
            float markW = markHeight * BrandArt.MarkWidth / BrandArt.MarkHeight;
            DrawMark(g, new RectangleF(x, y, markW, markHeight), color);
            float wordH = markHeight * 0.625f, wordW = wordH * BrandArt.WordmarkWidth / BrandArt.WordmarkHeight;
            float gap = markHeight * 0.31f;
            DrawWordmark(g, new RectangleF(x + markW + gap, y + (markHeight - wordH) / 2, wordW, wordH), color);
            return markW + gap + wordW;
        }

        static void Fill(Graphics g, GraphicsPath path, float w, float h, RectangleF box, Color color)
        {
            using (path)
            {
                float scale = Math.Min(box.Width / w, box.Height / h);
                using (var m = new Matrix())
                {
                    m.Translate(box.X + (box.Width - w * scale) / 2, box.Y + (box.Height - h * scale) / 2);
                    m.Scale(scale, scale);
                    path.Transform(m);
                }
                SmoothingMode before = g.SmoothingMode;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var b = new SolidBrush(color)) g.FillPath(b, path);
                g.SmoothingMode = before;
            }
        }

        /// <summary>
        /// SVG path data into a GDI+ path: M / L / C / Z (and their lower-case, relative forms, plus H / V), numbers
        /// separated by spaces or commas, a command letter repeating implicitly. Even-odd fill, as the artwork is drawn.
        /// </summary>
        public static GraphicsPath Parse(string d)
        {
            var path = new GraphicsPath(FillMode.Alternate);
            var nums = new List<float>();
            char cmd = ' ';
            PointF cur = PointF.Empty, start = PointF.Empty;
            int i = 0;
            while (i < d.Length)
            {
                char c = d[i];
                if (char.IsLetter(c) && c != 'e' && c != 'E')
                {
                    Flush(path, cmd, nums, ref cur, ref start);
                    cmd = c;
                    i++;
                    if (cmd == 'Z' || cmd == 'z')
                    {
                        path.CloseFigure();
                        cur = start;
                        cmd = ' ';
                    }
                    continue;
                }
                if (c == ' ' || c == ',' || c == '\t' || c == '\r' || c == '\n') { i++; continue; }
                int j = i + 1;
                while (j < d.Length && (char.IsDigit(d[j]) || d[j] == '.' || d[j] == 'e' || d[j] == 'E' || ((d[j] == '-' || d[j] == '+') && (d[j - 1] == 'e' || d[j - 1] == 'E'))))
                    j++;
                nums.Add(float.Parse(d.Substring(i, j - i), NumberStyles.Float, CultureInfo.InvariantCulture));
                i = j;
            }
            Flush(path, cmd, nums, ref cur, ref start);
            return path;
        }

        static void Flush(GraphicsPath path, char cmd, List<float> n, ref PointF cur, ref PointF start)
        {
            bool rel = char.IsLower(cmd);
            int k = 0;
            switch (char.ToUpperInvariant(cmd))
            {
                case 'M':
                    for (bool first = true; k + 1 < n.Count; k += 2, first = false)
                    {
                        var p = new PointF(n[k] + (rel ? cur.X : 0), n[k + 1] + (rel ? cur.Y : 0));
                        if (first) { path.StartFigure(); start = p; }
                        else path.AddLine(cur, p); // further pairs after M are line-tos
                        cur = p;
                    }
                    break;
                case 'L':
                    for (; k + 1 < n.Count; k += 2)
                    {
                        var p = new PointF(n[k] + (rel ? cur.X : 0), n[k + 1] + (rel ? cur.Y : 0));
                        path.AddLine(cur, p);
                        cur = p;
                    }
                    break;
                case 'H':
                    for (; k < n.Count; k++) { var p = new PointF(n[k] + (rel ? cur.X : 0), cur.Y); path.AddLine(cur, p); cur = p; }
                    break;
                case 'V':
                    for (; k < n.Count; k++) { var p = new PointF(cur.X, n[k] + (rel ? cur.Y : 0)); path.AddLine(cur, p); cur = p; }
                    break;
                case 'C':
                    for (; k + 5 < n.Count; k += 6)
                    {
                        float ox = rel ? cur.X : 0, oy = rel ? cur.Y : 0;
                        var p1 = new PointF(n[k] + ox, n[k + 1] + oy);
                        var p2 = new PointF(n[k + 2] + ox, n[k + 3] + oy);
                        var p = new PointF(n[k + 4] + ox, n[k + 5] + oy);
                        path.AddBezier(cur, p1, p2, p);
                        cur = p;
                    }
                    break;
            }
            n.Clear();
        }
    }
}
