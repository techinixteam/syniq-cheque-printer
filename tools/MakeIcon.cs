using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

// Draws the Syniq Cheque Printer icon (a cheque leaf) and writes a multi-size .ico:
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

    static Bitmap Draw(int s)
    {
        var b = new Bitmap(s, s, PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(b))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = s <= 24 ? SmoothingMode.None : SmoothingMode.AntiAlias;
            float u = s / 16f;
            Color ink = Color.FromArgb(255, 21, 78, 122), accent = Color.FromArgb(255, 230, 126, 34);
            // The leaf: a wide white card with a dark border.
            RectangleF leaf = new RectangleF(0.5f * u, 3.5f * u, 15f * u - 1, 9f * u - 1);
            using (var fill = new SolidBrush(Color.White)) g.FillRectangle(fill, leaf);
            using (var pen = new Pen(ink, Math.Max(1f, u))) g.DrawRectangle(pen, leaf.X, leaf.Y, leaf.Width, leaf.Height);
            // Payee and amount-in-words lines.
            using (var line = new SolidBrush(ink))
            {
                g.FillRectangle(line, 2.5f * u, 6f * u, 8f * u, Math.Max(1f, 0.9f * u));
                g.FillRectangle(line, 2.5f * u, 8.8f * u, 6f * u, Math.Max(1f, 0.9f * u));
            }
            // The amount box.
            using (var box = new SolidBrush(accent)) g.FillRectangle(box, 11f * u, 7.2f * u, 3f * u, 2.4f * u);
        }
        return b;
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
