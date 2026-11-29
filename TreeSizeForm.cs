using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing.Drawing2D;

namespace FileCommander;

// =====================================================================
//  Data model + scanner
// =====================================================================
public sealed class SizeNode
{
    public string Name = "", FullPath = "";
    public long Size;
    public int Files, Folders;
    public DateTime LastMod;
    public bool IsFilesNode;     // aggregated "[n files]" entry of a folder
    public bool Error;           // folder could not be read
    public SizeNode Parent;
    public List<SizeNode> Children;
    public bool Expanded;
    public int Depth;
    public bool HasChildren => Children is { Count: > 0 };
}

sealed class ScanContext
{
    public const int TopN = 200;
    public readonly Dictionary<string, (long size, int count)> Ext = new(StringComparer.OrdinalIgnoreCase);
    public readonly PriorityQueue<(string path, long size, DateTime mod), long> Top = new();

    public void AddFile(FileInfo fi, long len)
    {
        string ext = Path.GetExtension(fi.Name);
        ext = ext.Length == 0 ? Tr("(no extension)") : ext.ToLowerInvariant();
        Ext[ext] = Ext.TryGetValue(ext, out var e) ? (e.size + len, e.count + 1) : (len, 1);
        if (Top.Count < TopN) Top.Enqueue((fi.FullName, len, fi.LastWriteTime), len);
        else if (Top.TryPeek(out _, out long min) && len > min) Top.EnqueueDequeue((fi.FullName, len, fi.LastWriteTime), len);
    }
}

sealed class SizeScanner
{
    public sealed class Result
    {
        public SizeNode Root;
        public List<(string path, long size, DateTime mod)> TopFiles;
        public List<(string ext, long size, int count)> Extensions;
    }

    public long Files, Bytes, Dirs, Errors;
    public volatile string Current = "";
    readonly ConcurrentBag<ScanContext> contexts = new();
    CancellationToken ct;

    static readonly EnumerationOptions Opts = new() { IgnoreInaccessible = false, AttributesToSkip = 0 };
    static readonly Comparison<SizeNode> BySizeDesc = (a, b) => b.Size.CompareTo(a.Size);

    public Result Scan(string path, CancellationToken token)
    {
        ct = token;
        var root = new SizeNode { Name = path, FullPath = path, LastMod = Directory.GetLastWriteTime(path) };
        var ctx = new ScanContext();
        contexts.Add(ctx);
        ScanDir(root, ctx, true);

        var ext = new Dictionary<string, (long size, int count)>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in contexts)
            foreach (var (k, v) in c.Ext)
                ext[k] = ext.TryGetValue(k, out var e) ? (e.size + v.size, e.count + v.count) : v;

        return new Result
        {
            Root = root,
            TopFiles = contexts.SelectMany(c => c.Top.UnorderedItems.Select(x => x.Element))
                .OrderByDescending(x => x.size).Take(ScanContext.TopN).ToList(),
            Extensions = ext.Select(kv => (kv.Key, kv.Value.size, kv.Value.count))
                .OrderByDescending(x => x.size).ToList()
        };
    }

    void ScanDir(SizeNode node, ScanContext ctx, bool parallel)
    {
        ct.ThrowIfCancellationRequested();
        Current = node.FullPath;
        Interlocked.Increment(ref Dirs);
        var dirs = new List<SizeNode>();
        long fileBytes = 0;
        int fileCount = 0;
        DateTime last = DateTime.MinValue;
        try
        {
            foreach (var f in new DirectoryInfo(node.FullPath).EnumerateFileSystemInfos("*", Opts))
            {
                if (f is DirectoryInfo d)
                {
                    if ((d.Attributes & FileAttributes.ReparsePoint) != 0) continue; // junctions/symlinks: don't double count
                    dirs.Add(new SizeNode { Name = d.Name, FullPath = d.FullName, Parent = node, Depth = node.Depth + 1, LastMod = d.LastWriteTime });
                }
                else if (f is FileInfo fi)
                {
                    long len = fi.Length;
                    fileBytes += len;
                    fileCount++;
                    if (fi.LastWriteTime > last) last = fi.LastWriteTime;
                    ctx.AddFile(fi, len);
                    Interlocked.Increment(ref Files);
                    Interlocked.Add(ref Bytes, len);
                }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception)
        {
            node.Error = true;
            Interlocked.Increment(ref Errors);
        }

        if (parallel && dirs.Count > 1)
        {
            try
            {
                Parallel.ForEach(dirs,
                    new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 8), CancellationToken = ct },
                    d =>
                    {
                        var c = new ScanContext();
                        contexts.Add(c);
                        ScanDir(d, c, false);
                    });
            }
            catch (AggregateException) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
        }
        else
        {
            foreach (var d in dirs) ScanDir(d, ctx, false);
        }

        long size = fileBytes;
        int files = fileCount, folders = dirs.Count;
        foreach (var d in dirs)
        {
            size += d.Size;
            files += d.Files;
            folders += d.Folders;
            if (d.LastMod > last) last = d.LastMod;
        }
        node.Size = size;
        node.Files = files;
        node.Folders = folders;
        if (last > DateTime.MinValue) node.LastMod = last;

        var children = dirs;
        if (fileCount > 0)
            children.Add(new SizeNode
            {
                Name = fileCount == 1 ? Tr("[1 file]") : Fmt("[{0} files]", fileCount.ToString("N0")),
                FullPath = node.FullPath,
                IsFilesNode = true,
                Size = fileBytes,
                Files = fileCount,
                LastMod = last,
                Parent = node,
                Depth = node.Depth + 1
            });
        children.Sort(BySizeDesc);
        node.Children = children;
    }

    public static void Resort(SizeNode n)
    {
        for (var p = n; p != null; p = p.Parent) p.Children?.Sort(BySizeDesc);
    }
}

// =====================================================================
//  Treemap control (squarified)
// =====================================================================
public sealed class TreemapView : Control
{
    static readonly Color[] Palette =
    {
        Color.FromArgb(66, 133, 244), Color.FromArgb(244, 160, 0), Color.FromArgb(52, 168, 83),
        Color.FromArgb(234, 67, 53), Color.FromArgb(155, 89, 182), Color.FromArgb(0, 172, 193),
        Color.FromArgb(233, 30, 99), Color.FromArgb(141, 110, 99), Color.FromArgb(124, 179, 66),
        Color.FromArgb(92, 107, 192)
    };
    const int MaxDepth = 4;

    readonly List<(RectangleF r, SizeNode n, int depth, Color c)> rects = new();
    readonly ToolTip tip = new() { InitialDelay = 0, ReshowDelay = 0 };
    SizeNode node, hover;
    bool dirty = true;

    public event Action<SizeNode> NodeActivated;
    public event Action UpRequested;

    public TreemapView()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
    }

    public SizeNode Node
    {
        get => node;
        set { node = value; dirty = true; hover = null; Invalidate(); }
    }

    public void Refresh2() { dirty = true; Invalidate(); }

    protected override void OnResize(EventArgs e) { dirty = true; base.OnResize(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var t = ThemeManager.Current;
        var g = e.Graphics;
        g.Clear(t.ListBack);
        if (node == null || node.Size <= 0)
        {
            TextRenderer.DrawText(g, node == null ? "Select a folder and start a scan." : "This folder is empty.",
                Font, ClientRectangle, t.GrayText, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        if (dirty)
        {
            rects.Clear();
            var area = new RectangleF(1, 1, ClientSize.Width - 2, ClientSize.Height - 2);
            if (area.Width > 4 && area.Height > 4) Build(node, area, 0, 0);
            dirty = false;
        }

        using var border = new Pen(t.Dark ? Color.FromArgb(20, 20, 20) : Color.White);
        int labelH = LogicalToDeviceUnits(16);
        foreach (var (r, n, depth, c) in rects)
        {
            if (r.Width < 1 || r.Height < 1) continue;
            using (var br = new LinearGradientBrush(new RectangleF(r.X - 1, r.Y - 1, r.Width + 2, r.Height + 2),
                       Lerp(c, Color.White, 0.28), c, LinearGradientMode.ForwardDiagonal))
                g.FillRectangle(br, r);
            g.DrawRectangle(border, r.X, r.Y, r.Width, r.Height);
            if (r.Width > 46 && r.Height > labelH - 2)
            {
                var fore = Luma(c) > 150 ? Color.FromArgb(20, 20, 20) : Color.White;
                string text = $"{n.Name}  {Util.FormatSize(n.Size)}";
                var tr = Rectangle.Round(new RectangleF(r.X + 3, r.Y + 1, r.Width - 6, Math.Min(labelH, r.Height - 2)));
                TextRenderer.DrawText(g, text, Font, tr, fore,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }
        }
        if (hover != null)
        {
            var h = rects.FirstOrDefault(x => x.n == hover);
            if (h.n != null)
            {
                using var p = new Pen(t.Dark ? Color.White : Color.Black, 2);
                g.DrawRectangle(p, h.r.X + 1, h.r.Y + 1, h.r.Width - 2, h.r.Height - 2);
            }
        }
    }

    void Build(SizeNode parent, RectangleF area, int depth, int colorIdx)
    {
        var kids = parent.Children?.Where(c => c.Size > 0).ToList();
        if (kids == null || kids.Count == 0) return;
        var laid = new List<(RectangleF r, SizeNode n)>();
        Squarify(kids, area, laid);
        var t = ThemeManager.Current;
        for (int i = 0; i < laid.Count; i++)
        {
            var (r, k) = laid[i];
            int ci = depth == 0 ? i : colorIdx;
            Color baseC = k.IsFilesNode ? Color.FromArgb(150, 150, 150) : Palette[ci % Palette.Length];
            Color c = t.Dark ? Lerp(Lerp(baseC, Color.Black, 0.35), Color.White, 0.08 * depth) : Lerp(baseC, Color.White, 0.14 * depth);
            rects.Add((r, k, depth, c));
            int head = LogicalToDeviceUnits(16);
            if (depth + 1 < MaxDepth && !k.IsFilesNode && k.HasChildren && r.Width > 40 && r.Height > head + 20)
            {
                var inner = new RectangleF(r.X + 3, r.Y + head, r.Width - 6, r.Height - head - 3);
                if (inner.Width > 6 && inner.Height > 6) Build(k, inner, depth + 1, ci);
            }
        }
    }

    static void Squarify(List<SizeNode> items, RectangleF rect, List<(RectangleF, SizeNode)> output)
    {
        double total = items.Sum(x => (double)x.Size);
        if (total <= 0 || rect.Width <= 0 || rect.Height <= 0) return;
        double scale = rect.Width * (double)rect.Height / total;
        var row = new List<double>();
        var rowNodes = new List<SizeNode>();
        var r = rect;
        int i = 0;
        while (i < items.Count)
        {
            double a = items[i].Size * scale;
            double side = Math.Min(r.Width, r.Height);
            if (row.Count == 0 || Worst(row, a, side) <= Worst(row, -1, side))
            {
                row.Add(a);
                rowNodes.Add(items[i]);
                i++;
            }
            else
            {
                LayoutRow(row, rowNodes, ref r, output);
                row.Clear();
                rowNodes.Clear();
            }
        }
        if (row.Count > 0) LayoutRow(row, rowNodes, ref r, output);
    }

    static double Worst(List<double> row, double extra, double side)
    {
        double s = 0, max = 0, min = double.MaxValue;
        foreach (var a in row) { s += a; max = Math.Max(max, a); min = Math.Min(min, a); }
        if (extra >= 0) { s += extra; max = Math.Max(max, extra); min = Math.Min(min, extra); }
        if (s <= 0 || min <= 0 || side <= 0) return double.MaxValue;
        double w2 = side * side, s2 = s * s;
        return Math.Max(w2 * max / s2, s2 / (w2 * min));
    }

    static void LayoutRow(List<double> row, List<SizeNode> nodes, ref RectangleF r, List<(RectangleF, SizeNode)> output)
    {
        double s = row.Sum();
        if (r.Width >= r.Height)
        {
            float w = (float)(s / r.Height);
            float y = r.Y;
            for (int k = 0; k < row.Count; k++)
            {
                float h = (float)(row[k] / w);
                output.Add((new RectangleF(r.X, y, w, h), nodes[k]));
                y += h;
            }
            r = new RectangleF(r.X + w, r.Y, Math.Max(0, r.Width - w), r.Height);
        }
        else
        {
            float h = (float)(s / r.Width);
            float x = r.X;
            for (int k = 0; k < row.Count; k++)
            {
                float w = (float)(row[k] / h);
                output.Add((new RectangleF(x, r.Y, w, h), nodes[k]));
                x += w;
            }
            r = new RectangleF(r.X, r.Y + h, r.Width, Math.Max(0, r.Height - h));
        }
    }

    SizeNode HitTest(Point p)
    {
        for (int i = rects.Count - 1; i >= 0; i--)
            if (rects[i].r.Contains(p)) return rects[i].n;
        return null;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var h = HitTest(e.Location);
        if (h == hover) return;
        hover = h;
        Invalidate();
        if (h == null) { tip.Hide(this); return; }
        double pct = node.Size > 0 ? h.Size * 100.0 / node.Size : 0;
        string path = h.IsFilesNode ? Path.Combine(h.FullPath, h.Name) : h.FullPath;
        tip.Show($"{path}\n{Util.FormatSize(h.Size)}  ({pct:0.0} %)   {h.Files:N0} files" +
                 (h.IsFilesNode ? "" : $", {h.Folders:N0} folders") + "\nDouble-click: open   Right-click: up",
            this, e.X + 16, e.Y + 18);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        hover = null;
        tip.Hide(this);
        Invalidate();
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (e.Button != MouseButtons.Left) return;
        var h = HitTest(e.Location);
        if (h == null) return;
        // drill into the top-level block under the cursor (one level per double-click)
        var target = h;
        while (target.Parent != null && target.Parent != node) target = target.Parent;
        NodeActivated?.Invoke(target);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Right) UpRequested?.Invoke();
    }

    static Color Lerp(Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
    }

    static double Luma(Color c) => 0.299 * c.R + 0.587 * c.G + 0.114 * c.B;
}

// =====================================================================
//  Main window
// =====================================================================
public class TreeSizeForm : Form
{
    readonly Action<string, string> goTo;
    readonly RemoteProfile remote;      // set when the folder is on a remote server (du over ssh)
    readonly ToolStripTextBox tPath;
    readonly ToolStripButton bScan, bStop;
    readonly ToolStripDropDownButton bDrives;
    readonly ToolStrip bar, viewBar;
    readonly ListView tree, topList, extList;
    readonly TreemapView map;
    readonly ToolStripStatusLabel lblStatus, lblDrive;
    readonly ToolStripProgressBar progress;
    readonly System.Windows.Forms.Timer progressTimer = new() { Interval = 250 };
    Font boldCache;
    Font boldFont { get { if (boldCache == null || boldCache.Size != Font.Size || !ReferenceEquals(boldCache.FontFamily, Font.FontFamily)) boldCache = new Font(Font, FontStyle.Bold); return boldCache; } }
    readonly int indent;
    Bitmap folderBmp;

    SizeNode root;
    readonly List<SizeNode> visible = new();
    List<(string path, long size, DateTime mod)> topFiles = new();
    List<(string ext, long size, int count)> exts = new();
    SizeScanner scanner;
    CancellationTokenSource cts;
    Stopwatch sw;
    bool selPending;

    public TreeSizeForm(string startPath, Action<string, string> goTo, RemoteProfile remote = null)
    {
        this.goTo = goTo;
        this.remote = remote;
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = Tr("Disk Usage – TreeSize");
        ClientSize = new Size(1280, 780);
        MinimumSize = new Size(800, 450);
        StartPosition = FormStartPosition.WindowsDefaultLocation;
        Icon = AppIcon.Create();
        KeyPreview = true;

        indent = LogicalToDeviceUnits(16);

        // ---------- top bar ----------
        bar = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, Padding = new Padding(6, 3, 6, 3), CanOverflow = false };
        tPath = new ToolStripTextBox { AutoSize = false, Width = 300, Text = startPath, ToolTipText = Tr("Folder or drive to analyze") };
        tPath.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; StartScan(tPath.Text); } };
        var bBrowse = IconBtn("", Tr("Choose folder…"), Glyph.Explorer, IconTint.Amber, () =>
        {
            using var d = new FolderBrowserDialog { SelectedPath = tPath.Text };
            if (d.ShowDialog(this) == DialogResult.OK) { tPath.Text = d.SelectedPath; StartScan(d.SelectedPath); }
        });
        bDrives = new ToolStripDropDownButton(Tr("Drives")) { Tag = new IconSpec(Glyph.Drive), ToolTipText = Tr("Analyze a whole drive"), Enabled = remote == null };
        foreach (var drv in DriveInfo.GetDrives())
        {
            var root = drv.Name;
            bDrives.DropDownItems.Add($"{root}   ({drv.DriveType})", null, (s, e) => { tPath.Text = root; StartScan(root); });
        }
        bScan = IconBtn(Tr("Scan"), Tr("Start scan (F5)"), Glyph.Play, IconTint.Green, () => StartScan(tPath.Text), true);
        bStop = IconBtn(Tr("Stop"), Tr("Stop scan (Esc)"), Glyph.Stop, IconTint.Red, () => cts?.Cancel(), true);
        bStop.Enabled = false;
        var bUp = IconBtn("", Tr("Analyze parent folder"), Glyph.Up, IconTint.Fore, () =>
        {
            var p = Directory.GetParent(tPath.Text.TrimEnd('\\'));
            if (p != null) { tPath.Text = p.FullName; StartScan(p.FullName); }
        });
        var bOpen = IconBtn(Tr("Open in panel"), Tr("Show selected item in the file panel (Enter)"), Glyph.Forward, IconTint.Accent, () => OpenSelected(FilesActive), true);
        bar.Items.AddRange(new ToolStripItem[]
        {
            new ToolStripLabel(Tr("Folder:")), tPath, bBrowse, bUp, bDrives, new ToolStripSeparator(), bScan, bStop,
            new ToolStripSeparator(), bOpen
        });
        bar.Resize += (s, e) => FitPathBox();

        // ---------- tree list ----------
        tree = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            VirtualMode = true,
            OwnerDraw = true,
            HideSelection = false,
            MultiSelect = false,
            BorderStyle = BorderStyle.None,
            SmallImageList = new ImageList { ImageSize = new Size(1, LogicalToDeviceUnits(22)) }
        };
        DoubleBuffer(tree);
        tree.Columns.Add(Tr("Folder"), LogicalToDeviceUnits(280));
        tree.Columns.Add(Tr("Size"), LogicalToDeviceUnits(90), HorizontalAlignment.Right);
        tree.Columns.Add(Tr("% of parent"), LogicalToDeviceUnits(140));
        tree.Columns.Add(Tr("Files"), LogicalToDeviceUnits(80), HorizontalAlignment.Right);
        tree.Columns.Add(Tr("Folders"), LogicalToDeviceUnits(70), HorizontalAlignment.Right);
        tree.Columns.Add(Tr("Last change"), LogicalToDeviceUnits(120));
        tree.RetrieveVirtualItem += (s, e) => e.Item = new ListViewItem(new[] { e.ItemIndex < visible.Count ? visible[e.ItemIndex].Name : "", "", "", "", "", "" });
        tree.DrawColumnHeader += (s, e) => e.DrawDefault = true;
        tree.DrawItem += (s, e) => { };
        tree.DrawSubItem += Tree_DrawSubItem;
        tree.MouseDown += Tree_MouseDown;
        tree.DoubleClick += (s, e) => { if (Selected is { } n && n.HasChildren) Toggle(n); };
        tree.KeyDown += Tree_KeyDown;
        tree.SelectedIndexChanged += (s, e) => QueueSelection();
        tree.Enter += (s, e) => tree.Invalidate();
        tree.Leave += (s, e) => tree.Invalidate();
        tree.ContextMenuStrip = BuildTreeMenu();

        // ---------- right side views ----------
        map = new TreemapView { Dock = DockStyle.Fill };
        map.NodeActivated += n => SelectNode(n.IsFilesNode ? n.Parent : n);
        map.UpRequested += () => { if (map.Node?.Parent != null) SelectNode(map.Node.Parent); };

        topList = MakeList((Tr("Name"), 220, false), (Tr("Size"), 90, true), (Tr("Folder"), 330, false), (Tr("Modified"), 125, false));
        topList.RetrieveVirtualItem += (s, e) =>
        {
            if (e.ItemIndex >= topFiles.Count) { e.Item = new ListViewItem(new[] { "", "", "", "" }); return; }
            var f = topFiles[e.ItemIndex];
            var it = new ListViewItem(Path.GetFileName(f.path), IconCache.For(new FileItem { Name = Path.GetFileName(f.path), FullPath = f.path }));
            it.SubItems.Add(Util.FormatSize(f.size));
            it.SubItems.Add(Path.GetDirectoryName(f.path));
            it.SubItems.Add(f.mod.ToString("yyyy-MM-dd HH:mm"));
            e.Item = it;
        };
        topList.SmallImageList = IconCache.List;
        topList.DoubleClick += (s, e) => OpenSelected(true);
        topList.Enter += (s, e) => filesFocused = true;
        tree.Enter += (s, e) => filesFocused = false;
        topList.KeyDown += (s, e) =>
        {
            if (e.KeyCode == Keys.Enter) { OpenSelected(true); e.SuppressKeyPress = true; }
            else if (e.KeyCode == Keys.Delete) { DeleteSelected(true); e.SuppressKeyPress = true; }
        };
        topList.ContextMenuStrip = BuildFileMenu();
        _ = new HoverPreviewer(topList, i =>
            i < topFiles.Count && ImagePreview.IsImage(topFiles[i].path) ? topFiles[i].path : null);

        extList = MakeList((Tr("Type"), 150, false), (Tr("Size"), 100, true), (Tr("% of total"), 90, true), (Tr("Files"), 90, true), (Tr("Average"), 100, true));
        extList.RetrieveVirtualItem += (s, e) =>
        {
            if (e.ItemIndex >= exts.Count || root == null) { e.Item = new ListViewItem(new[] { "", "", "", "", "" }); return; }
            var x = exts[e.ItemIndex];
            var it = new ListViewItem(x.ext);
            it.SubItems.Add(Util.FormatSize(x.size));
            it.SubItems.Add(root.Size > 0 ? $"{x.size * 100.0 / root.Size:0.0} %" : "");
            it.SubItems.Add(x.count.ToString("N0"));
            it.SubItems.Add(Util.FormatSize(x.count > 0 ? x.size / x.count : 0));
            e.Item = it;
        };

        var viewHost = new Panel { Dock = DockStyle.Fill };
        topList.Visible = extList.Visible = false;
        viewHost.Controls.Add(map);
        viewHost.Controls.Add(topList);
        viewHost.Controls.Add(extList);

        viewBar = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, Padding = new Padding(4, 2, 4, 2), Tag = "tabs" };
        ToolStripButton ViewBtn(string text, char glyph, Control target)
        {
            var b = new ToolStripButton(text) { Tag = new IconSpec(glyph), TextImageRelation = TextImageRelation.ImageBeforeText, Padding = new Padding(6, 1, 6, 2) };
            b.Click += (s, e) =>
            {
                foreach (ToolStripItem i in viewBar.Items) if (i is ToolStripButton tb) tb.Checked = tb == b;
                map.Visible = target == map;
                topList.Visible = target == topList;
                extList.Visible = target == extList;
            };
            return b;
        }
        var vMap = ViewBtn(Tr("Treemap"), Glyph.CompareDirs, map);
        vMap.Checked = true;
        viewBar.Items.AddRange(new ToolStripItem[]
        {
            vMap, ViewBtn(Fmt("Largest files (top {0})", ScanContext.TopN), Glyph.NewFile, topList), ViewBtn(Tr("File types"), Glyph.Filter, extList)
        });

        var split = new SplitContainer { Dock = DockStyle.Fill, SplitterWidth = 6, Orientation = Orientation.Vertical };
        split.Panel1.Controls.Add(tree);
        split.Panel2.Controls.Add(viewHost);
        split.Panel2.Controls.Add(viewBar);

        // ---------- status ----------
        var status = new StatusStrip { SizingGrip = true };
        lblStatus = new ToolStripStatusLabel { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
        progress = new ToolStripProgressBar { Style = ProgressBarStyle.Marquee, Visible = false, Width = 140 };
        lblDrive = new ToolStripStatusLabel { Tag = "dim" };
        status.Items.AddRange(new ToolStripItem[] { lblStatus, progress, lblDrive });

        Controls.Add(split);
        Controls.Add(bar);
        Controls.Add(status);
        ResumeLayout(false);
        PerformLayout();
        ThemeManager.Apply(this);

        progressTimer.Tick += (s, e) => ShowProgress();
        Shown += (s, e) =>
        {
            split.SplitterDistance = (int)(split.Width * 0.6);
            FitPathBox();
            StartScan(startPath);
        };
    }

    // ---------- helpers ----------
    ToolStripButton IconBtn(string text, string tip, char glyph, IconTint tint, Action a, bool withText = false)
    {
        var b = new ToolStripButton(text)
        {
            ToolTipText = tip,
            Tag = new IconSpec(glyph, tint),
            DisplayStyle = withText ? ToolStripItemDisplayStyle.ImageAndText : ToolStripItemDisplayStyle.Image,
            TextImageRelation = TextImageRelation.ImageBeforeText,
            Padding = new Padding(3, 2, 3, 2)
        };
        b.Click += (s, e) => a();
        return b;
    }

    static void DoubleBuffer(Control c) =>
        typeof(Control).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.SetValue(c, true);

    ListView MakeList(params (string name, int width, bool right)[] cols)
    {
        var lv = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            VirtualMode = true,
            HideSelection = false,
            MultiSelect = false,
            BorderStyle = BorderStyle.None
        };
        DoubleBuffer(lv);
        foreach (var (name, width, right) in cols)
            lv.Columns.Add(name, LogicalToDeviceUnits(width), right ? HorizontalAlignment.Right : HorizontalAlignment.Left);
        return lv;
    }

    void FitPathBox()
    {
        int others = 0;
        foreach (ToolStripItem i in bar.Items)
            if (i != tPath) others += i.GetPreferredSize(Size.Empty).Width + i.Margin.Horizontal;
        int w = Math.Max(LogicalToDeviceUnits(150), bar.ClientSize.Width - others - bar.Padding.Horizontal - LogicalToDeviceUnits(16));
        if (tPath.Width != w) tPath.Width = w;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Escape:
                if (cts != null) cts.Cancel(); else Close();
                return true;
            case Keys.F5:
                StartScan(tPath.Text);
                return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        cts?.Cancel();
        progressTimer.Stop();
        base.OnFormClosing(e);
    }

    // =====================================================================
    //  Scanning
    // =====================================================================
    async void StartScan(string path)
    {
        path = remote != null ? path : Util.NormalizePath(path);
        if (path == null || (remote == null && !Directory.Exists(path))) { lblStatus.Text = Tr("Folder not found."); return; }
        if (cts != null) { cts.Cancel(); return; }
        tPath.Text = path;
        Text = Fmt("Disk Usage – {0}", path);
        cts = new CancellationTokenSource();
        var ct = cts.Token;
        scanner = new SizeScanner();
        sw = Stopwatch.StartNew();
        root = null;
        visible.Clear();
        tree.VirtualListSize = 0;
        topFiles = new();
        exts = new();
        topList.VirtualListSize = 0;
        extList.VirtualListSize = 0;
        map.Node = null;
        bScan.Enabled = false;
        bStop.Enabled = true;
        progress.Visible = true;
        progressTimer.Start();
        UpdateDriveLabel(path);

        SizeScanner.Result res = null;
        string error = null;
        var sc = scanner;
        try { res = remote != null ? await RemoteSizeScanner.ScanAsync(remote, path, ct) : await Task.Run(() => sc.Scan(path, ct), ct); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { error = ex.Message; }

        progressTimer.Stop();
        cts.Dispose();
        cts = null;
        if (IsDisposed) return;
        bScan.Enabled = true;
        bStop.Enabled = false;
        progress.Visible = false;

        if (res == null)
        {
            lblStatus.Text = error != null ? Tr("Error: ") + error : Tr("Scan stopped.");
            return;
        }
        root = res.Root;
        root.Expanded = true;
        topFiles = res.TopFiles;
        exts = res.Extensions;
        topList.VirtualListSize = topFiles.Count;
        extList.VirtualListSize = exts.Count;
        topList.Invalidate();
        extList.Invalidate();
        RebuildVisible(root);
        map.Node = root;
        lblStatus.Text = Fmt("{0}  in  {1} files,  {2} folders   –   scanned in {3} s", Util.FormatSize(root.Size),
                             root.Files.ToString("N0"), root.Folders.ToString("N0"), sw.Elapsed.TotalSeconds.ToString("0.0")) +
                         (sc.Errors > 0 ? Fmt("   –   {0} folder(s) not accessible", sc.Errors.ToString("N0")) : "");
        tree.Focus();
    }

    void ShowProgress()
    {
        var s = scanner;
        if (s == null) return;
        lblStatus.Text = Fmt("Scanning…  {0} files,  {1},  {2} folders   {3}", Interlocked.Read(ref s.Files).ToString("N0"),
                             Util.FormatSize(Interlocked.Read(ref s.Bytes)), Interlocked.Read(ref s.Dirs).ToString("N0"), s.Current);
    }

    async void UpdateDriveLabel(string path)
    {
        if (remote != null)
        {
            lblDrive.Text = Fmt("Remote: {0}", (string.IsNullOrWhiteSpace(remote.User) ? "" : remote.User + "@") + remote.Host);
            return;
        }
        string root = Path.GetPathRoot(path) ?? "";
        string txt = await Task.Run(() =>
        {
            try
            {
                var d = new DriveInfo(root);
                return Fmt("Drive {0}  {1} used,  {2} free of {3}", root, Util.FormatSize(d.TotalSize - d.AvailableFreeSpace),
                           Util.FormatSize(d.AvailableFreeSpace), Util.FormatSize(d.TotalSize));
            }
            catch { return ""; }
        });
        if (!IsDisposed) lblDrive.Text = txt;
    }

    // =====================================================================
    //  Tree list
    // =====================================================================
    SizeNode Selected =>
        tree.SelectedIndices.Count > 0 && tree.SelectedIndices[0] < visible.Count ? visible[tree.SelectedIndices[0]] : null;

    void RebuildVisible(SizeNode select)
    {
        visible.Clear();
        void Add(SizeNode n)
        {
            visible.Add(n);
            if (n.Expanded && n.Children != null)
                foreach (var c in n.Children) Add(c);
        }
        if (root != null) Add(root);
        tree.VirtualListSize = visible.Count;
        int idx = select == null ? -1 : visible.IndexOf(select);
        if (idx >= 0)
        {
            Native.SetSelected(tree, -1, false);
            Native.SetFocused(tree, idx);
            Native.SetSelected(tree, idx, true);
            tree.EnsureVisible(idx);
        }
        tree.Invalidate();
        QueueSelection();
    }

    void Toggle(SizeNode n)
    {
        if (!n.HasChildren) return;
        n.Expanded = !n.Expanded;
        RebuildVisible(n);
    }

    void SelectNode(SizeNode n)
    {
        if (n == null) return;
        for (var p = n.Parent; p != null; p = p.Parent) p.Expanded = true;
        RebuildVisible(n);
    }

    void QueueSelection()
    {
        if (selPending || !IsHandleCreated) return;
        selPending = true;
        BeginInvoke(new Action(() =>
        {
            selPending = false;
            var n = Selected;
            if (n == null) return;
            var target = n.IsFilesNode || !n.HasChildren ? n.Parent ?? n : n;
            if (map.Node != target) map.Node = target;
            double pct = n.Parent is { Size: > 0 } ? n.Size * 100.0 / n.Parent.Size : 100;
            if (cts == null)
                lblStatus.Text = $"{(n.IsFilesNode ? Path.Combine(n.FullPath, n.Name) : n.FullPath)}   –   {Util.FormatSize(n.Size)}  ({pct:0.0} % of parent)," +
                                 $"  {n.Files:N0} files" + (n.IsFilesNode ? "" : $",  {n.Folders:N0} folders") + (n.Error ? Tr("   –   access denied") : "");
        }));
    }

    void Tree_MouseDown(object sender, MouseEventArgs e)
    {
        var hit = tree.HitTest(e.Location);
        if (hit.Item == null || hit.Item.Index >= visible.Count) return;
        var n = visible[hit.Item.Index];
        int x0 = 4 + n.Depth * indent;
        if (e.Button == MouseButtons.Left && n.HasChildren && e.X >= x0 && e.X < x0 + indent) Toggle(n);
    }

    void Tree_KeyDown(object sender, KeyEventArgs e)
    {
        var n = Selected;
        if (n == null) return;
        switch (e.KeyCode)
        {
            case Keys.Right:
            case Keys.Add:
                if (n.HasChildren && !n.Expanded) Toggle(n);
                else if (n.HasChildren) SelectNode(n.Children[0]);
                break;
            case Keys.Left:
            case Keys.Subtract:
                if (n.Expanded) Toggle(n);
                else if (n.Parent != null) SelectNode(n.Parent);
                break;
            case Keys.Enter: OpenSelected(false); break;
            case Keys.Delete: DeleteSelected(false); break;
            default: return;
        }
        e.Handled = true;
        e.SuppressKeyPress = true;
    }

    void Tree_DrawSubItem(object sender, DrawListViewSubItemEventArgs e)
    {
        if (e.ItemIndex < 0 || e.ItemIndex >= visible.Count) return;
        var n = visible[e.ItemIndex];
        var t = ThemeManager.Current;
        var g = e.Graphics;
        bool sel = Native.IsSelected(tree, e.ItemIndex);
        bool focused = tree.Focused;
        Color back = sel ? (focused ? t.Accent : t.Checked) : t.ListBack;
        Color fore = sel && focused ? t.AccentFore : n.IsFilesNode ? t.GrayText : n.Error ? t.Red : t.ListFore;

        var r = e.Bounds;
        if (e.ColumnIndex == 0) r = new Rectangle(r.X, r.Y, tree.Columns[0].Width, r.Height);
        using (var bb = new SolidBrush(back)) g.FillRectangle(bb, r);
        const TextFormatFlags common = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        var font = n.Parent == null ? boldFont : tree.Font;

        switch (e.ColumnIndex)
        {
            case 0:
                {
                    int x = r.X + 4 + n.Depth * indent;
                    if (n.HasChildren)
                    {
                        int gs = LogicalToDeviceUnits(10);
                        var chev = Icons.Get(n.Expanded ? Glyph.ChevronDown : Glyph.ChevronRight, sel && focused ? t.AccentFore : t.GrayText, gs);
                        g.DrawImage(chev, x + (indent - gs) / 2, r.Y + (r.Height - gs) / 2, gs, gs);
                    }
                    x += indent;
                    int isz = LogicalToDeviceUnits(16);
                    Image icon;
                    if (n.IsFilesNode) icon = Icons.Get(Glyph.NewFile, sel && focused ? t.AccentFore : t.GrayText, isz);
                    else
                    {
                        if (folderBmp == null)
                        {
                            int idx = IconCache.For(new FileItem { IsDir = true, Name = "x" });
                            folderBmp = idx >= 0 ? (Bitmap)IconCache.List.Images[idx] : Icons.Get(Glyph.Explorer, t.Amber, isz);
                        }
                        icon = folderBmp;
                    }
                    g.DrawImage(icon, x, r.Y + (r.Height - isz) / 2, isz, isz);
                    x += isz + 5;
                    string name = n.Name + (n.Error ? "   (access denied)" : "");
                    TextRenderer.DrawText(g, name, font, new Rectangle(x, r.Y, Math.Max(0, r.Right - x - 2), r.Height), fore, common | TextFormatFlags.Left);
                    break;
                }
            case 1:
                TextRenderer.DrawText(g, Util.FormatSize(n.Size), font, Rectangle.Inflate(r, -4, 0), fore, common | TextFormatFlags.Right);
                break;
            case 2:
                {
                    double p = n.Parent == null ? 1 : n.Parent.Size > 0 ? (double)n.Size / n.Parent.Size : 0;
                    var br = Rectangle.Inflate(r, -5, -5);
                    if (br.Width > 4 && br.Height > 2)
                    {
                        using (var track = new SolidBrush(sel && focused ? Color.FromArgb(60, 255, 255, 255) : t.Dark ? Color.FromArgb(50, 50, 50) : Color.FromArgb(232, 232, 232)))
                            g.FillRectangle(track, br);
                        int w = (int)Math.Round(br.Width * Math.Clamp(p, 0, 1));
                        if (w > 0)
                        {
                            Color bc = p > 0.5 ? t.Red : p > 0.2 ? t.Orange : t.Blue;
                            if (sel && focused) bc = t.AccentFore;
                            using var fill = new SolidBrush(Color.FromArgb(sel && focused ? 160 : 200, bc));
                            g.FillRectangle(fill, br.X, br.Y, w, br.Height);
                        }
                    }
                    var tf = sel && focused ? t.AccentFore : t.ListFore;
                    TextRenderer.DrawText(g, $"{p * 100:0.0} %", tree.Font, r, tf, common | TextFormatFlags.HorizontalCenter);
                    break;
                }
            case 3:
                TextRenderer.DrawText(g, n.Files.ToString("N0"), tree.Font, Rectangle.Inflate(r, -4, 0), fore, common | TextFormatFlags.Right);
                break;
            case 4:
                TextRenderer.DrawText(g, n.IsFilesNode ? "" : n.Folders.ToString("N0"), tree.Font, Rectangle.Inflate(r, -4, 0), fore, common | TextFormatFlags.Right);
                break;
            case 5:
                TextRenderer.DrawText(g, n.LastMod == default ? "" : n.LastMod.ToString("yyyy-MM-dd HH:mm"), tree.Font, Rectangle.Inflate(r, -4, 0), fore, common | TextFormatFlags.Left);
                break;
        }
    }

    // =====================================================================
    //  Actions
    // =====================================================================
    ContextMenuStrip BuildTreeMenu()
    {
        var m = new ContextMenuStrip();
        m.Items.Add(Item(Tr("Open in panel"), "Enter", Glyph.Forward, () => OpenSelected(false)));
        m.Items.Add(Item(Tr("Show in Explorer"), "", Glyph.Explorer, () => ShowInExplorer(SelectedPath(false))));
        m.Items.Add(Item(Tr("Copy path"), "", Glyph.Copy, () => { var p = SelectedPath(false); if (p != null) Clipboard.SetText(p); }));
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add(Item(Tr("Analyze this folder"), "", Glyph.Play, () =>
        {
            var n = Selected;
            if (n != null) StartScan(n.FullPath);
        }));
        m.Items.Add(Item(Tr("Expand all below"), "", Glyph.ChevronDown, () =>
        {
            var n = Selected;
            if (n == null) return;
            void Exp(SizeNode x, int lvl) { if (!x.HasChildren || lvl > 6) return; x.Expanded = true; foreach (var c in x.Children) Exp(c, lvl + 1); }
            Exp(n, 0);
            RebuildVisible(n);
        }));
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add(Item(Tr("Delete to Recycle Bin…"), "Del", Glyph.Delete, () => DeleteSelected(false), IconTint.Red));
        return m;
    }

    ContextMenuStrip BuildFileMenu()
    {
        var m = new ContextMenuStrip();
        m.Items.Add(Item(Tr("Open in panel"), "Enter", Glyph.Forward, () => OpenSelected(true)));
        m.Items.Add(Item(Tr("Open file"), "", Glyph.OpenWith, () => { var p = SelectedPath(true); if (p != null) Util.ShellOpen(p, Path.GetDirectoryName(p), this); }));
        m.Items.Add(Item(Tr("Show in Explorer"), "", Glyph.Explorer, () => ShowInExplorer(SelectedPath(true))));
        m.Items.Add(Item(Tr("Copy path"), "", Glyph.Copy, () => { var p = SelectedPath(true); if (p != null) Clipboard.SetText(p); }));
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add(Item(Tr("Delete to Recycle Bin…"), "Del", Glyph.Delete, () => DeleteSelected(true), IconTint.Red));
        return m;
    }

    static ToolStripMenuItem Item(string text, string keys, char glyph, Action a, IconTint tint = IconTint.Fore)
    {
        var mi = new ToolStripMenuItem(text) { ShortcutKeyDisplayString = keys, Tag = new IconSpec(glyph, tint) };
        mi.Click += (s, e) => a();
        return mi;
    }

    /// <summary>Full path of the selected tree node or largest-files entry.</summary>
    bool filesFocused;
    bool FilesActive => filesFocused && topList.Visible;

    string SelectedPath(bool files)
    {
        if (files)
            return topList.SelectedIndices.Count > 0 ? topFiles[topList.SelectedIndices[0]].path : null;
        var n = Selected;
        return n?.FullPath;
    }

    void OpenSelected(bool files)
    {
        if (files)
        {
            if (topList.SelectedIndices.Count == 0) return;
            var p = topFiles[topList.SelectedIndices[0]].path;
            goTo(Path.GetDirectoryName(p), Path.GetFileName(p));
            return;
        }
        var n = Selected;
        if (n == null) return;
        if (n.IsFilesNode) goTo(n.FullPath, null);
        else
        {
            var parent = Path.GetDirectoryName(n.FullPath.TrimEnd('\\'));
            if (parent != null) goTo(parent, Path.GetFileName(n.FullPath.TrimEnd('\\')));
            else goTo(n.FullPath, null);
        }
    }

    void ShowInExplorer(string p)
    {
        if (p == null || remote != null) return;   // remote items are not local files
        try
        {
            if (File.Exists(p) || Directory.Exists(p)) Process.Start("explorer.exe", $"/select,\"{p}\"");
        }
        catch { }
    }

    SizeNode FindFolderNode(string dir)
    {
        if (root == null || !(Util.SamePath(dir, root.FullPath) || Util.IsSubPathOf(dir, root.FullPath))) return null;
        var n = root;
        string rel = Path.GetRelativePath(root.FullPath, dir);
        if (rel == ".") return n;
        foreach (var part in rel.Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            n = n.Children?.FirstOrDefault(c => !c.IsFilesNode && c.Name.Equals(part, StringComparison.OrdinalIgnoreCase));
            if (n == null) return null;
        }
        return n;
    }

    void DeleteSelected(bool fromFiles)
    {
        if (cts != null) return;
        if (remote != null) { lblStatus.Text = Tr("Not available for remote folders."); return; }
        string path;
        SizeNode node = null;
        long size;
        if (fromFiles)
        {
            if (topList.SelectedIndices.Count == 0) return;
            var f = topFiles[topList.SelectedIndices[0]];
            path = f.path;
            size = f.size;
        }
        else
        {
            node = Selected;
            if (node == null || node.IsFilesNode || node.Parent == null) return;
            path = node.FullPath;
            size = node.Size;
        }

        bool recycle = Util.SupportsRecycleBin(path);
        string msg = recycle
            ? Fmt("Move to the Recycle Bin?\n\n{0}\n({1})", path, Util.FormatSize(size))
            : Tr("This location has no Recycle Bin.\n\n") + Fmt("PERMANENTLY delete?\n\n{0}\n({1})", path, Util.FormatSize(size));
        if (MessageBox.Show(this, msg, Tr("Delete"), MessageBoxButtons.YesNo,
                recycle ? MessageBoxIcon.Question : MessageBoxIcon.Warning,
                recycle ? MessageBoxDefaultButton.Button1 : MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        try
        {
            if (recycle) Native.RecycleFiles(new[] { path }, Handle);
            else if (fromFiles) { Util.ClearAttributes(path); File.Delete(path); }
            else Directory.Delete(path, true);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, Tr("Delete"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        if (File.Exists(path) || Directory.Exists(path)) return; // cancelled or failed

        if (fromFiles)
        {
            int i = topFiles.FindIndex(x => x.path == path);
            if (i >= 0) topFiles.RemoveAt(i);
            topList.VirtualListSize = topFiles.Count;
            topList.Invalidate();
            var dirNode = FindFolderNode(Path.GetDirectoryName(path));
            if (dirNode != null)
            {
                var fn = dirNode.Children?.FirstOrDefault(c => c.IsFilesNode);
                if (fn != null)
                {
                    fn.Size -= size;
                    fn.Files--;
                    fn.Name = fn.Files == 1 ? Tr("[1 file]") : $"[{fn.Files:N0} files]";
                    if (fn.Files <= 0) dirNode.Children.Remove(fn);
                }
                for (var p = dirNode; p != null; p = p.Parent) { p.Size -= size; p.Files--; }
                SizeScanner.Resort(dirNode);
            }
            AdjustExt(Path.GetExtension(path), size, 1);
            RebuildVisible(Selected);
        }
        else
        {
            var parent = node.Parent;
            parent.Children.Remove(node);
            for (var p = parent; p != null; p = p.Parent)
            {
                p.Size -= node.Size;
                p.Files -= node.Files;
                p.Folders -= node.Folders + 1;
            }
            SizeScanner.Resort(parent);
            topFiles.RemoveAll(x => Util.IsSubPathOf(x.path, path));
            topList.VirtualListSize = topFiles.Count;
            RebuildVisible(parent);
        }
        map.Refresh2();
        extList.Invalidate();
        lblStatus.Text = Fmt("Deleted {0}  –  {1} freed.", path, Util.FormatSize(size));
    }

    void AdjustExt(string ext, long size, int count)
    {
        ext = ext.Length == 0 ? Tr("(no extension)") : ext.ToLowerInvariant();
        int i = exts.FindIndex(x => x.ext == ext);
        if (i < 0) return;
        var e = exts[i];
        if (e.count - count <= 0) exts.RemoveAt(i);
        else exts[i] = (e.ext, e.size - size, e.count - count);
        extList.VirtualListSize = exts.Count;
    }
}
