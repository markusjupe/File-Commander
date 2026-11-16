using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace FileCommander;

/// <summary>
/// The app logo: a blue→violet rounded square with two file panels (blue / amber header)
/// and an amber "transfer" badge. Drawn as vectors so it is crisp at every size.
/// </summary>
static class AppIcon
{
    static Icon cached;

    public static void Draw(Graphics g, int size)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        var state = g.Save();
        float s = size / 256f;
        g.ScaleTransform(s, s);
        bool tiny = size <= 24;

        // background squircle with gradient + gloss
        var bg = new RectangleF(8, 8, 240, 240);
        using (var path = Round(bg, tiny ? 48 : 56))
        {
            using (var grad = new LinearGradientBrush(new PointF(8, 8), new PointF(248, 248),
                       Color.FromArgb(37, 99, 235), Color.FromArgb(124, 58, 237)))
                g.FillPath(grad, path);
            if (!tiny)
            {
                using var gloss = new LinearGradientBrush(new RectangleF(0, 7, 256, 145),
                    Color.FromArgb(70, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), LinearGradientMode.Vertical);
                var clip = g.Clip;
                g.SetClip(path);
                g.FillRectangle(gloss, 8, 8, 240, 142);   // stay inside the brush range (no tiling band)
                g.Clip = clip;
            }
        }

        // two file panels
        float top = tiny ? 50 : 56, bottom = tiny ? 206 : 192;
        var lp = new RectangleF(tiny ? 36 : 40, top, tiny ? 88 : 84, bottom - top);
        var rp = new RectangleF(tiny ? 132 : 132, top, tiny ? 88 : 84, bottom - top);
        using var white = new SolidBrush(Color.FromArgb(248, 255, 255, 255));
        using var hdrL = new SolidBrush(Color.FromArgb(96, 165, 250));
        using var hdrR = new SolidBrush(Color.FromArgb(251, 191, 36));
        Panel(g, lp, white, hdrL, tiny);
        Panel(g, rp, white, hdrR, tiny);

        if (!tiny)
        {
            // file rows
            using var row = new SolidBrush(Color.FromArgb(203, 213, 225));
            using var sel = new SolidBrush(Color.FromArgb(191, 219, 254));
            float[] widths = { 1f, 0.72f, 0.88f, 0.6f };
            for (int i = 0; i < 4; i++)
            {
                float y = top + 38 + i * 21;
                using (var p1 = Round(new RectangleF(lp.X + 12, y, (lp.Width - 24) * widths[i], 10), 5)) g.FillPath(i == 1 ? sel : row, p1);
                using (var p2 = Round(new RectangleF(rp.X + 12, y, (rp.Width - 24) * widths[(i + 2) % 4], 10), 5)) g.FillPath(row, p2);
            }

            // transfer badge
            var c = new PointF(128, 196);
            const float r = 31;
            var circle = new RectangleF(c.X - r, c.Y - r, r * 2, r * 2);
            using (var shadow = new SolidBrush(Color.FromArgb(60, 30, 20, 80)))
                g.FillEllipse(shadow, circle.X + 2, circle.Y + 4, circle.Width, circle.Height);
            using (var amber = new LinearGradientBrush(circle, Color.FromArgb(252, 211, 77), Color.FromArgb(245, 158, 11), LinearGradientMode.Vertical))
                g.FillEllipse(amber, circle);
            using (var ring = new Pen(Color.White, 6))
                g.DrawEllipse(ring, circle);
            PointF[] arrow =
            {
                new(c.X - 16, c.Y - 6), new(c.X + 2, c.Y - 6), new(c.X + 2, c.Y - 16), new(c.X + 18, c.Y),
                new(c.X + 2, c.Y + 16), new(c.X + 2, c.Y + 6), new(c.X - 16, c.Y + 6)
            };
            using var wb = new SolidBrush(Color.White);
            g.FillPolygon(wb, arrow);
        }
        g.Restore(state);
    }

    static void Panel(Graphics g, RectangleF r, Brush body, Brush header, bool tiny)
    {
        using var p = Round(r, tiny ? 10 : 14);
        g.FillPath(body, p);
        var clip = g.Clip;
        g.SetClip(p);
        g.FillRectangle(header, r.X, r.Y, r.Width, tiny ? 34 : 24);
        g.Clip = clip;
    }

    static GraphicsPath Round(RectangleF r, float radius)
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

    public static Bitmap CreateBitmap(int size)
    {
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Transparent);
        Draw(g, size);
        return bmp;
    }

    /// <summary>Multi-size icon embedded in the exe (falls back to drawing one).</summary>
    public static Icon Create()
    {
        if (cached != null) return cached;
        try
        {
            using var s = typeof(AppIcon).Assembly.GetManifestResourceStream("FileCommander.app.ico");
            if (s != null) return cached = new Icon(s);
        }
        catch { }
        using var bmp = CreateBitmap(32);
        return cached = Icon.FromHandle(bmp.GetHicon());
    }

    /// <summary>Writes a PNG-compressed multi-resolution .ico file.</summary>
    public static void SaveIco(string path, params int[] sizes)
    {
        var pngs = new List<byte[]>();
        foreach (var sz in sizes)
        {
            using var b = CreateBitmap(sz);
            using var ms = new MemoryStream();
            b.Save(ms, ImageFormat.Png);
            pngs.Add(ms.ToArray());
        }
        using var fs = File.Create(path);
        using var bw = new BinaryWriter(fs);
        bw.Write((short)0);
        bw.Write((short)1);
        bw.Write((short)sizes.Length);
        int offset = 6 + 16 * sizes.Length;
        for (int i = 0; i < sizes.Length; i++)
        {
            int sz = sizes[i];
            bw.Write((byte)(sz >= 256 ? 0 : sz));
            bw.Write((byte)(sz >= 256 ? 0 : sz));
            bw.Write((byte)0);
            bw.Write((byte)0);
            bw.Write((short)1);
            bw.Write((short)32);
            bw.Write(pngs[i].Length);
            bw.Write(offset);
            offset += pngs[i].Length;
        }
        foreach (var p in pngs) bw.Write(p);
    }
}
