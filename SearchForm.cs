using System.Collections.Concurrent;
using System.Diagnostics;

namespace FileCommander;

/// <summary>Alt+F7: find files by name mask(s) and/or text content.</summary>
public class SearchForm : Form
{
    readonly TextBox tDir, tMask, tText;
    readonly CheckBox cSub, cCase, cDirs;
    readonly Button bStart;
    readonly ListView lv;
    readonly Label status;
    readonly Action<string, string> goTo;
    readonly List<FileSystemInfo> results = new();
    readonly ConcurrentQueue<FileSystemInfo> pending = new();
    readonly System.Windows.Forms.Timer flush = new() { Interval = 200 };
    CancellationTokenSource cts;
    volatile string currentDir = "";

    public SearchForm(string startDir, Action<string, string> goTo)
    {
        this.goTo = goTo;
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = Tr("Find files");
        ClientSize = new Size(900, 600);
        MinimumSize = new Size(600, 400);
        StartPosition = FormStartPosition.WindowsDefaultLocation;
        Icon = AppIcon.Create();

        var grid = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3, Padding = new Padding(8, 8, 8, 0) };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        tDir = new TextBox { Dock = DockStyle.Fill, Text = startDir };
        tMask = new TextBox { Dock = DockStyle.Fill, Text = "*" };
        tText = new TextBox { Dock = DockStyle.Fill };
        var bBrowse = new Button { Text = "…", Size = new Size(32, 25) };
        bBrowse.Click += (s, e) =>
        {
            using var d = new FolderBrowserDialog { SelectedPath = tDir.Text.Split(';')[0] };
            if (d.ShowDialog(this) == DialogResult.OK) tDir.Text = d.SelectedPath;
        };
        grid.Controls.Add(Lbl(Tr("Search in:")), 0, 0); grid.Controls.Add(tDir, 1, 0); grid.Controls.Add(bBrowse, 2, 0);
        grid.Controls.Add(Lbl(Tr("File name(s):")), 0, 1); grid.Controls.Add(tMask, 1, 1);
        grid.Controls.Add(Lbl(Tr("Containing text:")), 0, 2); grid.Controls.Add(tText, 1, 2);

        var opts = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = Padding.Empty };
        cSub = new CheckBox { Text = Tr("Subfolders"), Checked = true, AutoSize = true, Margin = new Padding(3, 7, 10, 3) };
        cCase = new CheckBox { Text = Tr("Case sensitive"), AutoSize = true, Margin = new Padding(3, 7, 10, 3) };
        cDirs = new CheckBox { Text = Tr("Find folders too"), Checked = true, AutoSize = true, Margin = new Padding(3, 7, 10, 3) };
        bStart = new Button { Text = Tr("Start search"), AutoSize = true, MinimumSize = new Size(110, 28) };
        bStart.Click += (s, e) => { if (cts != null) cts.Cancel(); else StartSearch(); };
        var hint = new Label
        {
            AutoSize = true,
            Tag = "dim",
            Margin = new Padding(10, 8, 3, 3),
            Text = Tr("Masks: *.txt;*.log   exclude: !*.bak   several folders: C:\\a;D:\\b")
        };
        opts.Controls.AddRange(new Control[] { cSub, cCase, cDirs, bStart, hint });
        grid.Controls.Add(opts, 1, 3);
        grid.SetColumnSpan(opts, 2);

        lv = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            VirtualMode = true,
            HideSelection = false,
            MultiSelect = true,
            SmallImageList = IconCache.List
        };
        typeof(Control).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.SetValue(lv, true);
        lv.Columns.Add(Tr("Name"), LogicalToDeviceUnits(240));
        lv.Columns.Add(Tr("Folder"), LogicalToDeviceUnits(380));
        lv.Columns.Add(Tr("Size"), LogicalToDeviceUnits(90), HorizontalAlignment.Right);
        lv.Columns.Add(Tr("Modified"), LogicalToDeviceUnits(125));
        lv.RetrieveVirtualItem += Lv_RetrieveVirtualItem;
        lv.DoubleClick += (s, e) => GoToSelected();
        _ = new HoverPreviewer(lv, i =>
            i < results.Count && results[i] is FileInfo && ImagePreview.IsImage(results[i].Name) ? results[i].FullName : null);

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(6, 4, 6, 4) };
        var bClose = new Button { Text = Tr("Close"), AutoSize = true, MinimumSize = new Size(90, 28) };
        var bGo = new Button { Text = Tr("Go to file"), AutoSize = true, MinimumSize = new Size(90, 28) };
        var bOpen = new Button { Text = Tr("Open"), AutoSize = true, MinimumSize = new Size(90, 28) };
        var bCopy = new Button { Text = Tr("Copy list"), AutoSize = true, MinimumSize = new Size(90, 28) };
        bClose.Click += (s, e) => Close();
        bGo.Click += (s, e) => GoToSelected();
        bOpen.Click += (s, e) =>
        {
            foreach (int i in lv.SelectedIndices.Cast<int>().Take(10))
                Util.ShellOpen(results[i].FullName, Path.GetDirectoryName(results[i].FullName), this);
        };
        bCopy.Click += (s, e) =>
        {
            if (results.Count > 0) Clipboard.SetText(string.Join(Environment.NewLine, results.Select(r => r.FullName)));
        };
        buttons.Controls.AddRange(new Control[] { bClose, bGo, bOpen, bCopy });

        status = new Label { Dock = DockStyle.Bottom, Height = 22, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(8, 0, 0, 0) };

        Controls.Add(lv);
        Controls.Add(grid);
        Controls.Add(status);
        Controls.Add(buttons);
        ResumeLayout(false);
        PerformLayout();
        ThemeManager.Apply(this);

        flush.Tick += (s, e) => Flush(true);
        Shown += (s, e) => { tMask.Focus(); tMask.SelectAll(); };
    }

    static Label Lbl(string t) => new() { Text = t, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 3, 3) };

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape)
        {
            if (cts != null) cts.Cancel(); else Close();
            return true;
        }
        if (keyData == Keys.Enter)
        {
            if (lv.Focused) GoToSelected();
            else if (cts == null) StartSearch();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        cts?.Cancel();
        flush.Stop();
        base.OnFormClosing(e);
    }

    void Lv_RetrieveVirtualItem(object sender, RetrieveVirtualItemEventArgs e)
    {
        if (e.ItemIndex >= results.Count) { e.Item = new ListViewItem(new[] { "", "", "", "" }); return; }
        var f = results[e.ItemIndex];
        var item = FileItem.From(f);
        var it = new ListViewItem(f.Name, IconCache.For(item));
        it.SubItems.Add(Path.GetDirectoryName(f.FullName));
        it.SubItems.Add(item.IsDir ? "<DIR>" : Util.FormatSize(item.Size));
        it.SubItems.Add(item.Modified.ToString("yyyy-MM-dd HH:mm"));
        e.Item = it;
    }

    void GoToSelected()
    {
        if (lv.SelectedIndices.Count == 0) return;
        var f = results[lv.SelectedIndices[0]];
        string dir = Path.GetDirectoryName(f.FullName);
        if (dir != null) goTo(dir, f.Name);
    }

    void Flush(bool searching)
    {
        while (pending.TryDequeue(out var f)) results.Add(f);
        if (lv.VirtualListSize != results.Count) lv.VirtualListSize = results.Count;
        if (searching) status.Text = Fmt("{0} found  –  searching {1}", results.Count.ToString("N0"), currentDir);
    }

    async void StartSearch()
    {
        var roots = tDir.Text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => x.Trim('"')).Where(Directory.Exists).ToList();
        if (roots.Count == 0) { status.Text = Tr("Folder not found."); return; }
        string mask = tMask.Text, text = tText.Text;
        bool sub = cSub.Checked, cs = cCase.Checked, dirs = cDirs.Checked;

        results.Clear();
        pending.Clear();
        lv.VirtualListSize = 0;
        cts = new CancellationTokenSource();
        var ct = cts.Token;
        bStart.Text = Tr("Stop");
        flush.Start();
        var sw = Stopwatch.StartNew();
        try
        {
            await Task.Run(() =>
            {
                foreach (var r in roots) Search(r, mask, text, sub, cs, dirs, ct);
            }, ct);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { status.Text = Tr("Error: ") + ex.Message; }
        flush.Stop();
        if (IsDisposed) return;
        Flush(false);
        status.Text = Fmt("{0} found in {1} s", results.Count.ToString("N0"), sw.Elapsed.TotalSeconds.ToString("0.0")) + (ct.IsCancellationRequested ? Tr("  (stopped)") : "");
        cts.Dispose();
        cts = null;
        bStart.Text = Tr("Start search");
    }

    void Search(string root, string mask, string text, bool sub, bool cs, bool dirs, CancellationToken ct)
    {
        var opts = new EnumerationOptions { RecurseSubdirectories = sub, IgnoreInaccessible = true, AttributesToSkip = 0 };
        var cmp = cs ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        currentDir = root;
        foreach (var f in new DirectoryInfo(root).EnumerateFileSystemInfos("*", opts))
        {
            ct.ThrowIfCancellationRequested();
            if (f is DirectoryInfo)
            {
                currentDir = f.FullName;
                if (dirs && text.Length == 0 && Util.MatchMask(f.Name, mask)) pending.Enqueue(f);
                continue;
            }
            if (!Util.MatchMask(f.Name, mask)) continue;
            if (text.Length > 0 && !FileContains(f.FullName, text, cmp, ct)) continue;
            pending.Enqueue(f);
        }
    }

    static bool FileContains(string path, string text, StringComparison cmp, CancellationToken ct)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);
            using var sr = new StreamReader(fs, System.Text.Encoding.UTF8, true);
            var buf = new char[1 << 16];
            string carry = "";
            int n;
            while ((n = sr.Read(buf, 0, buf.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                string chunk = carry + new string(buf, 0, n);
                if (chunk.Contains(text, cmp)) return true;
                int keep = Math.Min(text.Length - 1, chunk.Length);
                carry = keep > 0 ? chunk[^keep..] : "";
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { }
        return false;
    }
}
