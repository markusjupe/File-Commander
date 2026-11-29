namespace FileCommander;

/// <summary>Synchronize two directory trees (by size/date and optionally content).</summary>
public class SyncForm : Form
{
    enum SA { Equal, ToRight, ToLeft, Differ, Skip }

    class Row
    {
        public string Rel;
        public FileInfo L, R;
        public SA Action, Initial;
    }

    readonly TextBox tL, tR, tMask;
    readonly CheckBox cSub, cContent, cIgnoreDate, fRight, fLeft, fEq, fDiff;
    readonly Button bCompare, bSync, bStop;
    readonly ListView lv;
    readonly Label status;
    readonly ProgressBar pb;
    readonly Action onChanged;
    List<Row> allRows = new(), view = new();
    CancellationTokenSource cts;
    string rootL = "", rootR = "";

    public SyncForm(string left, string right, Action onChanged)
    {
        this.onChanged = onChanged;
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = Tr("Synchronize directories");
        ClientSize = new Size(1100, 700);
        StartPosition = FormStartPosition.WindowsDefaultLocation;
        Icon = AppIcon.Create();

        var top = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3, Padding = new Padding(8, 8, 8, 2) };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        tL = new TextBox { Dock = DockStyle.Fill, Text = left };
        tR = new TextBox { Dock = DockStyle.Fill, Text = right };
        tMask = new TextBox { Dock = DockStyle.Fill, Text = "*" };
        top.Controls.Add(Lbl(Tr("Left:")), 0, 0); top.Controls.Add(tL, 1, 0); top.Controls.Add(Browse(tL), 2, 0);
        top.Controls.Add(Lbl(Tr("Right:")), 0, 1); top.Controls.Add(tR, 1, 1); top.Controls.Add(Browse(tR), 2, 1);
        top.Controls.Add(Lbl(Tr("Files:")), 0, 2); top.Controls.Add(tMask, 1, 2);

        var opts = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = Padding.Empty };
        cSub = Chk(Tr("Subfolders"), true);
        cContent = Chk(Tr("Compare content (slower)"), false);
        cIgnoreDate = Chk(Tr("Ignore date"), false);
        bCompare = new Button { Text = Tr("Compare"), AutoSize = true, MinimumSize = new Size(100, 28) };
        bSync = new Button { Text = Tr("Synchronize…"), AutoSize = true, MinimumSize = new Size(110, 28), Enabled = false };
        bStop = new Button { Text = Tr("Stop"), AutoSize = true, MinimumSize = new Size(70, 28), Enabled = false };
        bCompare.Click += (s, e) => Compare();
        bSync.Click += (s, e) => Synchronize();
        bStop.Click += (s, e) => cts?.Cancel();
        opts.Controls.AddRange(new Control[] { cSub, cContent, cIgnoreDate, bCompare, bSync, bStop });
        top.Controls.Add(opts, 1, 3);
        top.SetColumnSpan(opts, 2);

        var show = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = Padding.Empty };
        fRight = Chk(Tr("→ copy to right"), true);
        fLeft = Chk(Tr("← copy to left"), true);
        fEq = Chk(Tr("= identical"), false);
        fDiff = Chk(Tr("≠ different (no action)"), true);
        foreach (var c in new[] { fRight, fLeft, fEq, fDiff }) c.CheckedChanged += (s, e) => ApplyView();
        var aR = SmallButton(Tr("Set →"), () => SetAction(SA.ToRight));
        var aL = SmallButton(Tr("Set ←"), () => SetAction(SA.ToLeft));
        var aS = SmallButton(Tr("Skip"), () => SetAction(SA.Skip));
        var aD = SmallButton(Tr("Default"), () => SetAction(null));
        show.Controls.Add(new Label { Text = Tr("Show:"), AutoSize = true, Margin = new Padding(3, 7, 3, 3) });
        show.Controls.AddRange(new Control[] { fRight, fLeft, fEq, fDiff });
        show.Controls.Add(new Label { Text = Tr("    Selected rows:"), AutoSize = true, Margin = new Padding(3, 7, 3, 3) });
        show.Controls.AddRange(new Control[] { aR, aL, aS, aD });
        top.Controls.Add(show, 1, 4);
        top.SetColumnSpan(show, 2);

        lv = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            VirtualMode = true,
            HideSelection = false,
            MultiSelect = true
        };
        typeof(Control).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.SetValue(lv, true);
        lv.Columns.Add(Tr("File"), LogicalToDeviceUnits(420));
        lv.Columns.Add(Tr("Left size"), LogicalToDeviceUnits(90), HorizontalAlignment.Right);
        lv.Columns.Add(Tr("Left date"), LogicalToDeviceUnits(130));
        lv.Columns.Add(Tr("Action"), LogicalToDeviceUnits(60), HorizontalAlignment.Center);
        lv.Columns.Add(Tr("Right size"), LogicalToDeviceUnits(90), HorizontalAlignment.Right);
        lv.Columns.Add(Tr("Right date"), LogicalToDeviceUnits(130));
        lv.RetrieveVirtualItem += Lv_RetrieveVirtualItem;
        lv.DoubleClick += (s, e) =>
        {
            if (lv.SelectedIndices.Count == 0) return;
            var r = view[lv.SelectedIndices[0]];
            if (r.L != null && r.R != null) new FileCompareForm(r.L.FullName, r.R.FullName).Show(this);
        };
        var ctx = new ContextMenuStrip();
        ctx.Items.Add(Tr("Copy → right"), null, (s, e) => SetAction(SA.ToRight));
        ctx.Items.Add(Tr("Copy ← left"), null, (s, e) => SetAction(SA.ToLeft));
        ctx.Items.Add(Tr("Skip"), null, (s, e) => SetAction(SA.Skip));
        ctx.Items.Add(Tr("Default action"), null, (s, e) => SetAction(null));
        ctx.Items.Add(new ToolStripSeparator());
        ctx.Items.Add(Tr("Compare files…"), null, (s, e) =>
        {
            if (lv.SelectedIndices.Count == 0) return;
            var r = view[lv.SelectedIndices[0]];
            if (r.L != null && r.R != null) new FileCompareForm(r.L.FullName, r.R.FullName).Show(this);
        });
        lv.ContextMenuStrip = ctx;

        status = new Label { Dock = DockStyle.Bottom, Height = 22, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(8, 0, 0, 0), AutoEllipsis = true };
        pb = new ProgressBar { Dock = DockStyle.Bottom, Height = 8, Maximum = 1000, Visible = false };

        Controls.Add(lv);
        Controls.Add(top);
        Controls.Add(pb);
        Controls.Add(status);
        AcceptButton = bCompare;
        ResumeLayout(false);
        PerformLayout();
        ThemeManager.Apply(this);
        status.Text =Tr("Double-click a row to compare file contents. Right-click to change the action.");
    }

    static Label Lbl(string t) => new() { Text = t, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 3, 3) };
    static CheckBox Chk(string t, bool c) => new() { Text = t, Checked = c, AutoSize = true, Margin = new Padding(3, 7, 10, 3) };

    static Button SmallButton(string t, Action a)
    {
        var b = new Button { Text = t, AutoSize = true, MinimumSize = new Size(64, 26) };
        b.Click += (s, e) => a();
        return b;
    }

    Button Browse(TextBox target)
    {
        var b = new Button { Text = "…", Size = new Size(32, 25) };
        b.Click += (s, e) =>
        {
            using var d = new FolderBrowserDialog { SelectedPath = target.Text };
            if (d.ShowDialog(this) == DialogResult.OK) target.Text = d.SelectedPath;
        };
        return b;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        cts?.Cancel();
        base.OnFormClosing(e);
    }

    void Busy(bool busy)
    {
        bCompare.Enabled = !busy;
        bSync.Enabled = !busy && allRows.Any(r => r.Action is SA.ToRight or SA.ToLeft);
        bStop.Enabled = busy;
        pb.Visible = busy;
        UseWaitCursor = busy;
    }

    static string Glyph(SA a) => a switch
    {
        SA.ToRight => "→",
        SA.ToLeft => "←",
        SA.Equal => "=",
        SA.Differ => "≠",
        _ => "×"
    };

    void Lv_RetrieveVirtualItem(object sender, RetrieveVirtualItemEventArgs e)
    {
        if (e.ItemIndex >= view.Count) { e.Item = new ListViewItem(new[] { "", "", "", "", "", "" }); return; }
        var r = view[e.ItemIndex];
        var it = new ListViewItem(r.Rel);
        it.SubItems.Add(r.L != null ? Util.FormatSize(r.L.Length) : "");
        it.SubItems.Add(r.L != null ? r.L.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss") : "");
        it.SubItems.Add(Glyph(r.Action));
        it.SubItems.Add(r.R != null ? Util.FormatSize(r.R.Length) : "");
        it.SubItems.Add(r.R != null ? r.R.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss") : "");
        var t = ThemeManager.Current;
        it.ForeColor = r.Action switch
        {
            SA.ToRight => t.Blue,
            SA.ToLeft => t.Green,
            SA.Differ => t.Red,
            SA.Skip => t.GrayText,
            _ => t.ListFore
        };
        it.BackColor = t.ListBack;
        e.Item = it;
    }

    void ApplyView()
    {
        view = allRows.Where(r => r.Initial switch
        {
            SA.ToRight => fRight.Checked,
            SA.ToLeft => fLeft.Checked,
            SA.Equal => fEq.Checked,
            _ => fDiff.Checked
        }).ToList();
        lv.SelectedIndices.Clear();
        lv.VirtualListSize = view.Count;
        lv.Invalidate();
        UpdateSummary();
    }

    void UpdateSummary()
    {
        int toR = allRows.Count(r => r.Action == SA.ToRight), toL = allRows.Count(r => r.Action == SA.ToLeft);
        long bR = allRows.Where(r => r.Action == SA.ToRight).Sum(r => r.L.Length);
        long bL = allRows.Where(r => r.Action == SA.ToLeft).Sum(r => r.R.Length);
        int eq = allRows.Count(r => r.Action == SA.Equal), diff = allRows.Count(r => r.Action == SA.Differ);
        status.Text = Fmt("{0} files:   → {1} ({2})    ← {3} ({4})    = {5}    ≠ {6}", allRows.Count.ToString("N0"),
            toR.ToString("N0"), Util.FormatSize(bR), toL.ToString("N0"), Util.FormatSize(bL), eq.ToString("N0"), diff.ToString("N0"));
        bSync.Enabled = toR + toL > 0 && cts == null;
    }

    void SetAction(SA? a)
    {
        foreach (int i in lv.SelectedIndices)
        {
            var r = view[i];
            SA na = a ?? r.Initial;
            if (na == SA.ToRight && r.L == null) continue;
            if (na == SA.ToLeft && r.R == null) continue;
            r.Action = na;
        }
        lv.Invalidate();
        UpdateSummary();
    }

    async void Compare()
    {
        string l = tL.Text.Trim().Trim('"'), r = tR.Text.Trim().Trim('"');
        if (!Directory.Exists(l) || !Directory.Exists(r)) { status.Text = Tr("Both folders must exist."); return; }
        if (Util.SamePath(l, r)) { status.Text = Tr("Left and right are the same folder."); return; }
        rootL = l;
        rootR = r;
        string mask = tMask.Text;
        bool sub = cSub.Checked, content = cContent.Checked, ignoreDate = cIgnoreDate.Checked;
        cts = new CancellationTokenSource();
        var ct = cts.Token;
        Busy(true);
        pb.Style = ProgressBarStyle.Marquee;
        status.Text = Tr("Comparing…");
        try
        {
            allRows = await Task.Run(() => BuildRows(l, r, mask, sub, content, ignoreDate, ct), ct);
        }
        catch (OperationCanceledException) { status.Text = Tr("Stopped."); }
        catch (Exception ex) { status.Text = Tr("Error: ") + ex.Message; }
        cts.Dispose();
        cts = null;
        pb.Style = ProgressBarStyle.Continuous;
        Busy(false);
        ApplyView();
    }

    static Dictionary<string, FileInfo> Enumerate(string root, string mask, bool sub, CancellationToken ct)
    {
        var d = new Dictionary<string, FileInfo>(StringComparer.OrdinalIgnoreCase);
        var opts = new EnumerationOptions { RecurseSubdirectories = sub, IgnoreInaccessible = true, AttributesToSkip = 0 };
        foreach (var f in new DirectoryInfo(root).EnumerateFiles("*", opts))
        {
            ct.ThrowIfCancellationRequested();
            if (Util.MatchMask(f.Name, mask)) d[Path.GetRelativePath(root, f.FullName)] = f;
        }
        return d;
    }

    static List<Row> BuildRows(string l, string r, string mask, bool sub, bool content, bool ignoreDate, CancellationToken ct)
    {
        var L = Enumerate(l, mask, sub, ct);
        var R = Enumerate(r, mask, sub, ct);
        var keys = L.Keys.Union(R.Keys, StringComparer.OrdinalIgnoreCase).ToList();
        keys.Sort(StringComparer.OrdinalIgnoreCase);
        var rows = new List<Row>(keys.Count);
        foreach (var k in keys)
        {
            ct.ThrowIfCancellationRequested();
            L.TryGetValue(k, out var lf);
            R.TryGetValue(k, out var rf);
            SA a;
            if (lf == null) a = SA.ToLeft;
            else if (rf == null) a = SA.ToRight;
            else
            {
                bool sameSize = lf.Length == rf.Length;
                double dt = (lf.LastWriteTimeUtc - rf.LastWriteTimeUtc).TotalSeconds;
                bool sameTime = Math.Abs(dt) <= 2;
                if (sameSize && (sameTime || ignoreDate))
                    a = content && !SafeEqual(lf.FullName, rf.FullName, ct) ? SA.Differ : SA.Equal;
                else if (content && sameSize && SafeEqual(lf.FullName, rf.FullName, ct))
                    a = SA.Equal;
                else if (ignoreDate || sameTime)
                    a = SA.Differ;
                else
                    a = dt > 0 ? SA.ToRight : SA.ToLeft;
            }
            rows.Add(new Row { Rel = k, L = lf, R = rf, Action = a, Initial = a });
        }
        return rows;
    }

    static bool SafeEqual(string a, string b, CancellationToken ct)
    {
        try { return Util.FilesEqual(a, b, ct); }
        catch (OperationCanceledException) { throw; }
        catch { return false; }
    }

    async void Synchronize()
    {
        var todo = allRows.Where(r => r.Action is SA.ToRight or SA.ToLeft).ToList();
        if (todo.Count == 0) return;
        int toR = todo.Count(r => r.Action == SA.ToRight), toL = todo.Count - toR;
        long total = todo.Sum(r => r.Action == SA.ToRight ? r.L.Length : r.R.Length);
        if (MessageBox.Show(this,
                Fmt("Copy {0} file(s) to the right and {1} file(s) to the left?\n({2} in total)\n\n", toR.ToString("N0"), toL.ToString("N0"), Util.FormatSize(total)) +
                "Existing files in the target will be overwritten.",
                Tr("Synchronize"), MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;

        cts = new CancellationTokenSource();
        var ct = cts.Token;
        Busy(true);
        pb.Value = 0;
        int errors = 0;
        var errorList = new List<string>();
        string rl = rootL, rr = rootR;
        var progress = new Progress<(long done, string file)>(p =>
        {
            pb.Value = total > 0 ? (int)Math.Clamp(p.done * 1000 / total, 0, 1000) : 0;
            status.Text = Tr("Copying ") + p.file;
        });
        IProgress<(long, string)> rep = progress;
        try
        {
            await Task.Run(() =>
            {
                long done = 0;
                foreach (var r in todo)
                {
                    ct.ThrowIfCancellationRequested();
                    var src = r.Action == SA.ToRight ? r.L : r.R;
                    string dest = Path.Combine(r.Action == SA.ToRight ? rr : rl, r.Rel);
                    rep.Report((done, r.Rel));
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                        if (File.Exists(dest)) Util.ClearAttributes(dest);
                        File.Copy(src.FullName, dest, true);
                    }
                    catch (Exception ex)
                    {
                        errors++;
                        if (errorList.Count < 20) errorList.Add($"{r.Rel}: {ex.Message}");
                    }
                    done += src.Length;
                }
            }, ct);
        }
        catch (OperationCanceledException) { }
        cts.Dispose();
        cts = null;
        Busy(false);
        onChanged?.Invoke();
        if (errors > 0)
            MessageBox.Show(this, Fmt("{0} file(s) could not be copied:\n\n", errors) + string.Join("\n", errorList),
                Tr("Synchronize"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        Compare();
    }
}
