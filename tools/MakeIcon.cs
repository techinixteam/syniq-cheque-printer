using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using Syniq.ChequePrinter;

// Draws the Syniq Cheque Printer icon (the SyniQ app tile, src/Brand.cs) and writes a multi-size .ico:
// 32-bit BMP frames for 16-48 px, a PNG frame for 256 px.
internal static class MakeIcon
{
    static int Main(string[] args)
    {
        string path = args.Length > 0 ? args[0] : "app.ico";
        int[] sizes = { 16, 20, 24, 32, 40, 48, 256 };
        var frames = new List<byte[]>();
        foreach (int s in sizes)
        {
            using (Bitmap b = Draw(s)) frames.Add(s >= 256 ? Png(b) : Dib(b));
        }
        using (var fs = new FileStream(path, FileMode.Create))
        using (var w = new BinaryWriter(fs))
        {
            w.Write((short)0);
            w.Write((short)1);
            w.Write((short)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                w.Write((byte)0);
                w.Write((byte)0);
                w.Write((short)1);
                w.Write((short)32);
                w.Write(frames[i].Length);
                w.Write(offset);
                offset += frames[i].Length;
            }
            foreach (byte[] f in frames) w.Write(f);
        }
        Console.WriteLine("icon written: " + path);
        return 0;
    }

    /// <summary>
    /// The SyniQ app tile: a rounded square in the logo cobalt (bright at the top, deep at the bottom, as the web's
    /// sign-in hero) with the white SyniQ mark - the same artwork as the web (src/BrandArt.cs). A tile rather than
    /// the bare mark so the tray icon is not mistaken for a browser tab's.
    /// </summary>
    static Bitmap Draw(int s)
    {
        var b = new Bitmap(s, s, PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(b))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            // At 16-24 px the tile fills the square (a margin would waste the few pixels there are).
            float inset = s <= 24 ? 0f : s * 0.04f;
            var tile = new RectangleF(inset, inset, s - 2 * inset, s - 2 * inset);
            float r = tile.Width * 0.22f;
            using (GraphicsPath shape = Rounded(tile, r))
            using (var fill = new LinearGradientBrush(new PointF(0, tile.Top), new PointF(0, tile.Bottom), Brand.CobaltBright, Brand.CobaltDeep))
                g.FillPath(fill, shape);
            // The mark, about three quarters of the tile wide, centred (a touch high reads as centred).
            float mw = tile.Width * (s <= 24 ? 0.84f : 0.74f);
            float mh = mw * BrandArt.MarkHeight / BrandArt.MarkWidth;
            Brand.DrawMark(g, new RectangleF(tile.X + (tile.Width - mw) / 2, tile.Y + (tile.Height - mh) / 2 - tile.Height * 0.02f, mw, mh), Color.White);
        }
        return b;
    }

    static GraphicsPath Rounded(RectangleF r, float radius)
    {
        float d = radius * 2;
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    static byte[] Png(Bitmap b)
    {
        using (var ms = new MemoryStream())
        {
            b.Save(ms, ImageFormat.Png);
            return ms.ToArray();
        }
    }

    static byte[] Dib(Bitmap b)
    {
        int s = b.Width, maskStride = ((s + 31) / 32) * 4;
        using (var ms = new MemoryStream())
        using (var w = new BinaryWriter(ms))
        {
            w.Write(40); w.Write(s); w.Write(s * 2); w.Write((short)1); w.Write((short)32);
            w.Write(0); w.Write(s * s * 4 + maskStride * s); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
            for (int y = s - 1; y >= 0; y--)
                for (int x = 0; x < s; x++)
                {
                    Color c = b.GetPixel(x, y);
                    w.Write(c.B); w.Write(c.G); w.Write(c.R); w.Write(c.A);
                }
            for (int y = s - 1; y >= 0; y--)
            {
                var row = new byte[maskStride];
                for (int x = 0; x < s; x++)
                    if (b.GetPixel(x, y).A == 0) row[x / 8] |= (byte)(0x80 >> (x % 8));
                w.Write(row);
            }
            return ms.ToArray();
        }
    }
}
