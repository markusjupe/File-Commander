using System.Collections.Concurrent;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace FileCommander;

/// <summary>
/// Thumbnail loading (GDI+ for common formats, Windows shell thumbnail handlers for HEIC/HEIF/WebP/AVIF)
/// and the shared hover popup.
/// </summary>
public static class ImagePreview
{
    public static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".jfif", ".jpe", ".bmp", ".gif", ".tif", ".tiff", ".ico",
        ".heic", ".heif", ".hif", ".webp", ".avif"
    };

    static readonly HashSet<string> GdiExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".jfif", ".jpe", ".bmp", ".gif", ".tif", ".tiff", ".ico"
    };

    public static bool IsImage(string name) => Extensions.Contains(Path.GetExtension(name));

    /// <summary>Thumbnail for the tile view (fits into max x max, keeps the aspect ratio). Null if the image cannot be read.</summary>
    public static async Task<Bitmap> ThumbnailAsync(string path, int max)
    {
        var e = await Load(path, max);
        return e?.Image;
    }

    // ---------------- cache ----------------
    sealed class Entry
    {
        public Bitmap Image;
        public string Info;
        public string Error;
    }

    const int CacheSize = 40;
    static readonly Dictionary<string, Entry> cache = new();
    static readonly LinkedList<string> lru = new();
    static PreviewPopup popup;
    static int requestId;

    public static async void Show(Control anchor, string path, Point screenPt)
    {
        int id = ++requestId;
        int max = (int)Math.Round(380 * anchor.DeviceDpi / 96.0);
        FileInfo fi;
        try { fi = new FileInfo(path); if (!fi.Exists) return; }
        catch { return; }
        string key = path + "|" + fi.LastWriteTimeUtc.Ticks + "|" + max;

        if (!cache.TryGetValue(key, out var entry))
        {
            entry = await Load(path, max);
            if (cache.TryAdd(key, entry))
            {
                lru.AddFirst(key);
                while (lru.Count > CacheSize)
                {
                    var old = lru.Last!.Value;
                    lru.RemoveLast();
                    if (cache.Remove(old, out var e) && e.Image != null && popup?.Image != e.Image) e.Image.Dispose();
                }
            }
        }
        else
        {
            lru.Remove(key);
            lru.AddFirst(key);
        }

        if (id != requestId || anchor.IsDisposed) return; // mouse moved on meanwhile
        var form = anchor.FindForm();
        if (form == null || !form.Visible) return;
        if (popup == null || popup.IsDisposed) popup = new PreviewPopup();   // may have been disposed with its owner
        string info = entry.Info ?? "";
        info = (info.Length > 0 ? info + "   ·   " : "") + Util.FormatSize(fi.Length) + "   ·   " + fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm");
        popup.SetContent(entry.Image, fi.Name, info, entry.Error);
        popup.ShowNear(form, screenPt);
    }

    public static void Hide()
    {
        requestId++;
        if (popup is { IsDisposed: false, Visible: true }) popup.Hide();
    }

    static async Task<Entry> Load(string path, int max)
    {
        string ext = Path.GetExtension(path);
        if (GdiExt.Contains(ext))
        {
            try { return await Task.Run(() => LoadGdi(path, max)); }
            catch { /* fall back to the shell below */ }
        }
        try
        {
            var bmp = await StaWorker.Run(() => ShellThumbnail(path, max));
            if (bmp != null) return new Entry { Image = bmp, Info = ext.TrimStart('.').ToUpperInvariant() };
        }
        catch { }
        string hint = ext.ToLowerInvariant() is ".heic" or ".heif" or ".hif"
            ? Tr("No preview available.\nInstall \"HEIF Image Extensions\" from the Microsoft Store.")
            : ext.ToLowerInvariant() is ".webp" or ".avif"
                ? Tr("No preview available.\nInstall the \"WebP / AV1 Image Extension\" from the Microsoft Store.")
                : Tr("No preview available.");
        return new Entry { Error = hint };
    }

    static Entry LoadGdi(string path, int max)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var img = Image.FromStream(fs, false, false);
        int w = img.Width, h = img.Height;
        var rot = RotateFlipType.RotateNoneFlipNone;
        if (Array.IndexOf(img.PropertyIdList, 0x0112) >= 0)
        {
            try
            {
                rot = img.GetPropertyItem(0x0112)!.Value![0] switch
                {
                    2 => RotateFlipType.RotateNoneFlipX,
                    3 => RotateFlipType.Rotate180FlipNone,
                    4 => RotateFlipType.Rotate180FlipX,
                    5 => RotateFlipType.Rotate90FlipX,
                    6 => RotateFlipType.Rotate90FlipNone,
                    7 => RotateFlipType.Rotate270FlipX,
                    8 => RotateFlipType.Rotate270FlipNone,
                    _ => RotateFlipType.RotateNoneFlipNone
                };
            }
            catch { }
        }
        bool swap = rot is RotateFlipType.Rotate90FlipNone or RotateFlipType.Rotate90FlipX or RotateFlipType.Rotate270FlipNone or RotateFlipType.Rotate270FlipX;
        int dw = swap ? h : w, dh = swap ? w : h;
        double s = Math.Min(1.0, Math.Min((double)max / dw, (double)max / dh));
        int tw = Math.Max(1, (int)Math.Round((swap ? dh : dw) * s)), th = Math.Max(1, (int)Math.Round((swap ? dw : dh) * s));
        var bmp = new Bitmap(tw, th, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(img, 0, 0, tw, th);
        }
        if (rot != RotateFlipType.RotateNoneFlipNone) bmp.RotateFlip(rot);
        string fmt = Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
        return new Entry { Image = bmp, Info = $"{dw} × {dh} px   ·   {fmt}" };
    }

    // ---------------- Windows shell thumbnails ----------------
    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr phbm);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SIZE { public int cx, cy; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern void SHCreateItemFromParsingName(string path, IntPtr pbc, [MarshalAs(UnmanagedType.LPStruct)] Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory ppv);

    [DllImport("gdi32.dll")]
    static extern bool DeleteObject(IntPtr h);

    /// <summary>Thumbnail from the Windows shell (must be called on an STA thread). Null if no thumbnail handler exists.</summary>
    public static Bitmap ShellThumbnail(string path, int px)
    {
        const int SIIGBF_BIGGERSIZEOK = 0x1, SIIGBF_THUMBNAILONLY = 0x8;
        SHCreateItemFromParsingName(path, IntPtr.Zero, typeof(IShellItemImageFactory).GUID, out var factory);
        try
        {
            int hr = factory.GetImage(new SIZE { cx = px, cy = px }, SIIGBF_BIGGERSIZEOK | SIIGBF_THUMBNAILONLY, out var hbm);
            if (hr != 0 || hbm == IntPtr.Zero) return null;
            try { return Image.FromHbitmap(hbm); }
            finally { DeleteObject(hbm); }
        }
        finally { Marshal.ReleaseComObject(factory); }
    }
}

/// <summary>Single background STA thread for shell COM calls.</summary>
static class StaWorker
{
    static BlockingCollection<Action> queue;

    public static Task<T> Run<T>(Func<T> f)
    {
        if (queue == null)
        {
            queue = new BlockingCollection<Action>();
            var t = new Thread(() => { foreach (var a in queue.GetConsumingEnumerable()) a(); }) { IsBackground = true, Name = "ShellThumbnails" };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        queue.Add(() =>
        {
            try { tcs.SetResult(f()); }
            catch (Exception ex) { tcs.SetException(ex); }
        });
        return tcs.Task;
    }
}

/// <summary>Borderless, non-activating, click-through popup showing an image + caption.</summary>
sealed class PreviewPopup : Form
{
    public Bitmap Image { get; private set; }
    string title = "", info = "", error;
    Rectangle imgRect;

    public PreviewPopup()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        DoubleBuffered = true;
        AutoScaleMode = AutoScaleMode.None;
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x08000000 | 0x80; // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
            cp.ClassStyle |= 0x20000;        // CS_DROPSHADOW
            return cp;
        }
    }

    protected override void WndProc(ref Message m)
    {
        const int WM_NCHITTEST = 0x84, HTTRANSPARENT = -1, WM_MOUSEACTIVATE = 0x21, MA_NOACTIVATE = 3;
        if (m.Msg == WM_NCHITTEST) { m.Result = (IntPtr)HTTRANSPARENT; return; }
        if (m.Msg == WM_MOUSEACTIVATE) { m.Result = (IntPtr)MA_NOACTIVATE; return; }
        base.WndProc(ref m);
    }

    public void SetContent(Bitmap img, string title, string info, string error)
    {
        Image = img;
        this.title = title;
        this.info = info;
        this.error = error;
    }

    int S(int v) => (int)Math.Round(v * DeviceDpi / 96.0);

    public void ShowNear(Form owner, Point cursor)
    {
        int pad = S(8), captionH = S(40);
        int maxImg = S(380);
        Size isz;
        if (Image != null)
        {
            double s = Math.Min(1.0, Math.Min((double)maxImg / Image.Width, (double)maxImg / Image.Height));
            isz = new Size(Math.Max(1, (int)(Image.Width * s)), Math.Max(1, (int)(Image.Height * s)));
        }
        else isz = new Size(S(300), S(70));
        int w = Math.Max(isz.Width, S(240)) + pad * 2;
        int h = isz.Height + pad * 2 + captionH;
        imgRect = new Rectangle((w - isz.Width) / 2, pad, isz.Width, isz.Height);

        var wa = Screen.FromPoint(cursor).WorkingArea;
        int off = S(18);
        int x = cursor.X + off, y = cursor.Y + off;
        if (x + w > wa.Right) x = cursor.X - off - w;
        if (y + h > wa.Bottom) y = Math.Max(wa.Top, cursor.Y - off - h);
        if (x < wa.Left) x = wa.Left;
        Bounds = new Rectangle(x, y, w, h);

        if (!Visible) Show(owner);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var t = ThemeManager.Current;
        var g = e.Graphics;
        g.Clear(t.Strip);
        using (var p = new Pen(t.Border)) g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);

        if (Image != null)
        {
            // checkerboard behind transparent images
            int c = S(8);
            using (var b1 = new SolidBrush(t.Dark ? Color.FromArgb(58, 58, 58) : Color.FromArgb(235, 235, 235)))
            using (var b2 = new SolidBrush(t.Dark ? Color.FromArgb(44, 44, 44) : Color.White))
            {
                g.SetClip(imgRect);
                for (int yy = imgRect.Top; yy < imgRect.Bottom; yy += c)
                for (int xx = imgRect.Left; xx < imgRect.Right; xx += c)
                    g.FillRectangle((((xx - imgRect.Left) / c + (yy - imgRect.Top) / c) & 1) == 0 ? b1 : b2, xx, yy, c, c);
                g.ResetClip();
            }
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(Image, imgRect);
        }
        else
        {
            TextRenderer.DrawText(g, error ?? "", Font, imgRect, t.GrayText,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
        }

        int pad = S(8);
        var r1 = new Rectangle(pad, imgRect.Bottom + S(4), Width - pad * 2, S(18));
        var r2 = new Rectangle(pad, r1.Bottom, Width - pad * 2, S(18));
        using var bold = new Font(Font, FontStyle.Bold);
        const TextFormatFlags f = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
        TextRenderer.DrawText(g, title, bold, r1, t.Fore, f);
        TextRenderer.DrawText(g, info, Font, r2, t.GrayText, f);
    }
}

/// <summary>Attaches hover-preview behaviour to a ListView.</summary>
public sealed class HoverPreviewer
{
    public static bool Enabled = true;

    readonly ListView lv;
    readonly Func<int, string> pathAt;
    readonly System.Windows.Forms.Timer timer = new() { Interval = 450 };
    int hoverIdx = -1;

    /// <param name="pathAt">returns the full path for a row if it is an image file, otherwise null</param>
    public HoverPreviewer(ListView lv, Func<int, string> pathAt)
    {
        this.lv = lv;
        this.pathAt = pathAt;
        lv.MouseMove += OnMove;
        lv.MouseLeave += (s, e) => Cancel();
        lv.MouseDown += (s, e) => Cancel();
        lv.MouseWheel += (s, e) => Cancel();
        lv.KeyDown += (s, e) => Cancel();
        lv.Disposed += (s, e) => { Cancel(); timer.Dispose(); };
        timer.Tick += OnTick;
    }

    void OnMove(object sender, MouseEventArgs e)
    {
        if (!Enabled) return;
        int idx = lv.HitTest(e.Location).Item?.Index ?? -1;
        if (idx == hoverIdx) return;
        hoverIdx = idx;
        timer.Stop();
        ImagePreview.Hide();
        if (idx >= 0 && pathAt(idx) != null) timer.Start();
    }

    void OnTick(object sender, EventArgs e)
    {
        timer.Stop();
        if (!Enabled || hoverIdx < 0) return;
        var pt = Cursor.Position;
        if (!lv.ClientRectangle.Contains(lv.PointToClient(pt))) return;
        if (Form.ActiveForm == null) return; // app not in foreground
        var path = pathAt(hoverIdx);
        if (path != null) ImagePreview.Show(lv, path, pt);
    }

    public void Cancel()
    {
        timer.Stop();
        hoverIdx = -1;
        ImagePreview.Hide();
    }
}
