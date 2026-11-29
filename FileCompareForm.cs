using System.Text.RegularExpressions;

namespace FileCommander;

/// <summary>Side-by-side text diff (Myers algorithm) with binary fallback.</summary>
public class FileCompareForm : Form
{
    enum RowKind { Equal, Changed, Deleted, Inserted, Info }

    class DiffRow
    {
        public int L = -1, R = -1;
        public string LT = "", RT = "";
        public RowKind Kind;
    }

    readonly TextBox tA, tB;
    readonly CheckBox cWs, cCase;
    readonly ListView lv;
    readonly Label summary;
    List<DiffRow> rows = new();
    List<int> diffStarts = new();
    int curDiff = -1;

    public FileCompareForm(string a, string b)
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = Tr("Compare files");
        ClientSize = new Size(1200, 720);
        StartPosition = FormStartPosition.WindowsDefaultLocation;
        KeyPreview = true;
        Icon = AppIcon.Create();

        var top = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3, Padding = new Padding(8, 8, 8, 2) };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        tA = new TextBox { Dock = DockStyle.Fill, Text = a ?? "" };
        tB = new TextBox { Dock = DockStyle.Fill, Text = b ?? "" };
        top.Controls.Add(Lbl(Tr("Left file:")), 0, 0);
        top.Controls.Add(tA, 1, 0);
        top.Controls.Add(BrowseButton(tA), 2, 0);
        top.Controls.Add(Lbl(Tr("Right file:")), 0, 1);
        top.Controls.Add(tB, 1, 1);
        top.Controls.Add(BrowseButton(tB), 2, 1);

        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = Padding.Empty };
        cWs = new CheckBox { Text = Tr("Ignore whitespace"), AutoSize = true, Margin = new Padding(3, 7, 10, 3) };
        cCase = new CheckBox { Text = Tr("Ignore case"), AutoSize = true, Margin = new Padding(3, 7, 10, 3) };
        var bCompare = new Button { Text = Tr("Compare"), AutoSize = true, MinimumSize = new Size(90, 28) };
        var bPrev = new Button { Text = Tr("▲ Prev diff"), AutoSize = true, MinimumSize = new Size(90, 28) };
        var bNext = new Button { Text = Tr("▼ Next diff"), AutoSize = true, MinimumSize = new Size(90, 28) };
        var bSwap = new Button { Text = Tr("⇄ Swap"), AutoSize = true, MinimumSize = new Size(70, 28) };
        bCompare.Click += (s, e) => RunCompare();
        bPrev.Click += (s, e) => GoDiff(-1);
        bNext.Click += (s, e) => GoDiff(1);
        bSwap.Click += (s, e) => { (tA.Text, tB.Text) = (tB.Text, tA.Text); RunCompare(); };
        summary = new Label { AutoSize = true, Margin = new Padding(12, 8, 3, 3), Font = new Font(Font, FontStyle.Bold) };
        flow.Controls.AddRange(new Control[] { cWs, cCase, bCompare, bPrev, bNext, bSwap, summary });
        top.Controls.Add(flow, 1, 2);
        top.SetColumnSpan(flow, 2);

        lv = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            VirtualMode = true,
            Font = Util.MonoFont(9.75f),
            HideSelection = false,
            MultiSelect = false,
            GridLines = false
        };
        typeof(Control).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.SetValue(lv, true);
        lv.Columns.Add("#", LogicalToDeviceUnits(55), HorizontalAlignment.Right);
        lv.Columns.Add(Tr("Left"), 400);
        lv.Columns.Add("#", LogicalToDeviceUnits(55), HorizontalAlignment.Right);
        lv.Columns.Add(Tr("Right"), 400);
        lv.RetrieveVirtualItem += Lv_RetrieveVirtualItem;
        lv.Resize += (s, e) => FitColumns();

        var legend = new Label
        {
            Dock = DockStyle.Bottom,
            Height = 22,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(8, 0, 0, 0),
            Text = Tr("Yellow = changed    Red = only left    Green = only right        F7 / F8 = previous / next difference")
        };

        Controls.Add(lv);
        Controls.Add(top);
        Controls.Add(legend);
        AcceptButton = bCompare;
        ResumeLayout(false);
        PerformLayout();
        ThemeManager.Apply(this);
        Shown +=(s, e) => { FitColumns(); if (tA.Text != "" && tB.Text != "") RunCompare(); };
    }

    static Label Lbl(string t) => new() { Text = t, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 3, 3) };

    Button BrowseButton(TextBox target)
    {
        var b = new Button { Text = "…", Size = new Size(32, 25) };
        b.Click += (s, e) =>
        {
            using var d = new OpenFileDialog();
            if (File.Exists(target.Text)) d.FileName = target.Text;
            if (d.ShowDialog(this) == DialogResult.OK) target.Text = d.FileName;
        };
        return b;
    }

    void FitColumns()
    {
        int w = lv.ClientSize.Width - lv.Columns[0].Width - lv.Columns[2].Width - 2;
        if (w < 200) return;
        lv.Columns[1].Width = w / 2;
        lv.Columns[3].Width = w - w / 2;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Escape) Close();
        else if (e.KeyCode == Keys.F8) GoDiff(1);
        else if (e.KeyCode == Keys.F7) GoDiff(-1);
        else return;
        e.Handled = true;
    }

    void Lv_RetrieveVirtualItem(object sender, RetrieveVirtualItemEventArgs e)
    {
        var r = e.ItemIndex < rows.Count ? rows[e.ItemIndex] : new DiffRow();
        var it = new ListViewItem(r.L >= 0 ? (r.L + 1).ToString() : "");
        it.SubItems.Add(r.LT.Replace("\t", "    "));
        it.SubItems.Add(r.R >= 0 ? (r.R + 1).ToString() : "");
        it.SubItems.Add(r.RT.Replace("\t", "    "));
        var t = ThemeManager.Current;
        it.BackColor = r.Kind switch
        {
            RowKind.Changed => t.DiffChanged,
            RowKind.Deleted => t.DiffDeleted,
            RowKind.Inserted => t.DiffInserted,
            RowKind.Info => t.DiffInfo,
            _ => t.ListBack
        };
        it.ForeColor = r.Kind == RowKind.Equal ? t.ListFore : t.DiffFore;
        e.Item = it;
    }

    void GoDiff(int dir)
    {
        if (diffStarts.Count == 0) return;
        curDiff = Math.Clamp(curDiff + dir, 0, diffStarts.Count - 1);
        int row = diffStarts[curDiff];
        lv.SelectedIndices.Clear();
        lv.SelectedIndices.Add(row);
        lv.EnsureVisible(Math.Min(row + 12, rows.Count - 1));
        lv.EnsureVisible(Math.Max(row - 3, 0));
        lv.FocusedItem = lv.Items[row];
        lv.Focus();
        summary.Text = Fmt("{0}    [difference {1} of {2}]", baseSummary, curDiff + 1, diffStarts.Count);
    }

    string baseSummary = "";

    async void RunCompare()
    {
        string a = tA.Text.Trim().Trim('"'), b = tB.Text.Trim().Trim('"');
        if (!File.Exists(a) || !File.Exists(b)) { summary.Text = Tr("Select two existing files."); return; }
        summary.Text = Tr("Comparing…");
        bool ws = cWs.Checked, ic = cCase.Checked;
        Text = Fmt("Compare:  {0}  ↔  {1}", Path.GetFileName(a), Path.GetFileName(b));
        List<DiffRow> res;
        string sum;
        try { (res, sum) = await Task.Run(() => Compute(a, b, ws, ic)); }
        catch (Exception ex) { summary.Text = Tr("Error: ") + ex.Message; return; }
        rows = res;
        lv.VirtualListSize = 0;
        lv.VirtualListSize = rows.Count;
        diffStarts = new List<int>();
        for (int i = 0; i < rows.Count; i++)
            if (rows[i].Kind is not (RowKind.Equal or RowKind.Info) && (i == 0 || rows[i - 1].Kind == RowKind.Equal))
                diffStarts.Add(i);
        baseSummary = sum;
        summary.Text = sum;
        curDiff = -1;
        lv.Invalidate();
        if (diffStarts.Count > 0) GoDiff(1);
    }

    static (List<DiffRow>, string) Compute(string a, string b, bool ws, bool ic)
    {
        var rows = new List<DiffRow>();
        if (Util.IsBinary(a) || Util.IsBinary(b))
        {
            long la = new FileInfo(a).Length, lb = new FileInfo(b).Length;
            long off = FirstDifference(a, b);
            string msg = off < 0
                ? Tr("Binary files are identical.")
                : Fmt("Binary files differ at offset 0x{0:X} ({1:N0}).   Sizes: {2:N0} / {3:N0} bytes", off, off, la, lb);
            rows.Add(new DiffRow { Kind = RowKind.Info, LT = msg, RT = msg });
            return (rows, off < 0 ? Tr("Files are identical") : Tr("Binary files differ"));
        }

        var linesA = File.ReadAllLines(a);
        var linesB = File.ReadAllLines(b);
        var ids = new Dictionary<string, int>();
        int Id(string s)
        {
            if (ws) s = Regex.Replace(s.Trim(), @"\s+", " ");
            if (ic) s = s.ToLowerInvariant();
            if (!ids.TryGetValue(s, out int id)) { id = ids.Count; ids[s] = id; }
            return id;
        }
        var ia = linesA.Select(Id).ToArray();
        var ib = linesB.Select(Id).ToArray();
        var ops = Diff.Compute(ia, ib);

        int changed = 0, deleted = 0, inserted = 0;
        var dels = new List<int>();
        var ins = new List<int>();
        void Flush()
        {
            int n = Math.Max(dels.Count, ins.Count);
            for (int k = 0; k < n; k++)
            {
                var r = new DiffRow();
                if (k < dels.Count) { r.L = dels[k]; r.LT = linesA[dels[k]]; }
                if (k < ins.Count) { r.R = ins[k]; r.RT = linesB[ins[k]]; }
                r.Kind = r.L >= 0 && r.R >= 0 ? RowKind.Changed : r.L >= 0 ? RowKind.Deleted : RowKind.Inserted;
                if (r.Kind == RowKind.Changed) changed++; else if (r.Kind == RowKind.Deleted) deleted++; else inserted++;
                rows.Add(r);
            }
            dels.Clear();
            ins.Clear();
        }
        foreach (var (op, ai, bi) in ops)
        {
            switch (op)
            {
                case Diff.Op.Delete: dels.Add(ai); break;
                case Diff.Op.Insert: ins.Add(bi); break;
                default:
                    Flush();
                    rows.Add(new DiffRow { L = ai, R = bi, LT = linesA[ai], RT = linesB[bi], Kind = RowKind.Equal });
                    break;
            }
        }
        Flush();
        string sum = changed + deleted + inserted == 0
            ? Tr("Files are identical") + (ws || ic ? " (with the selected options)" : "")
            : Fmt("{0} changed,  {1} only left,  {2} only right", changed, deleted, inserted);
        return (rows, sum);
    }

    static long FirstDifference(string a, string b)
    {
        using var fa = File.OpenRead(a);
        using var fb = File.OpenRead(b);
        var ba = new byte[1 << 16];
        var bb = new byte[1 << 16];
        long pos = 0;
        while (true)
        {
            int na = fa.ReadAtLeast(ba, ba.Length, false);
            int nb = fb.ReadAtLeast(bb, bb.Length, false);
            int n = Math.Min(na, nb);
            for (int i = 0; i < n; i++) if (ba[i] != bb[i]) return pos + i;
            if (na != nb) return pos + n;
            if (na == 0) return -1;
            pos += n;
        }
    }
}

/// <summary>Myers O(ND) diff on integer-encoded lines.</summary>
static class Diff
{
    public enum Op { Equal, Delete, Insert }
    const int MaxD = 5000;

    public static List<(Op op, int a, int b)> Compute(int[] A, int[] B)
    {
        var result = new List<(Op, int, int)>();
        int pre = 0;
        while (pre < A.Length && pre < B.Length && A[pre] == B[pre]) pre++;
        int suf = 0;
        while (suf < A.Length - pre && suf < B.Length - pre && A[A.Length - 1 - suf] == B[B.Length - 1 - suf]) suf++;

        for (int i = 0; i < pre; i++) result.Add((Op.Equal, i, i));
        int n = A.Length - pre - suf, m = B.Length - pre - suf;
        var mid = Myers(A, pre, n, B, pre, m);
        if (mid == null)
        {
            for (int i = 0; i < n; i++) result.Add((Op.Delete, pre + i, -1));
            for (int j = 0; j < m; j++) result.Add((Op.Insert, -1, pre + j));
        }
        else result.AddRange(mid);
        for (int i = 0; i < suf; i++) result.Add((Op.Equal, A.Length - suf + i, B.Length - suf + i));
        return result;
    }

    static List<(Op, int, int)> Myers(int[] A, int ao, int n, int[] B, int bo, int m)
    {
        var res = new List<(Op, int, int)>();
        if (n == 0) { for (int j = 0; j < m; j++) res.Add((Op.Insert, -1, bo + j)); return res; }
        if (m == 0) { for (int i = 0; i < n; i++) res.Add((Op.Delete, ao + i, -1)); return res; }

        int max = n + m;
        int offset = max + 1;
        var v = new int[2 * max + 3];
        var trace = new List<int[]>();
        int found = -1;
        for (int d = 0; d <= max && found < 0; d++)
        {
            if (d > MaxD) return null;
            for (int k = -d; k <= d; k += 2)
            {
                int x = (k == -d || (k != d && v[offset + k - 1] < v[offset + k + 1]))
                    ? v[offset + k + 1]
                    : v[offset + k - 1] + 1;
                int y = x - k;
                while (x < n && y < m && A[ao + x] == B[bo + y]) { x++; y++; }
                v[offset + k] = x;
                if (x >= n && y >= m) { found = d; break; }
            }
            var snap = new int[2 * d + 1];
            Array.Copy(v, offset - d, snap, 0, 2 * d + 1);
            trace.Add(snap);
        }

        var rev = new List<(Op, int, int)>();
        int bx = n, by = m;
        for (int d = found; d > 0; d--)
        {
            var prev = trace[d - 1];
            int o = d - 1;
            int k = bx - by;
            int prevK = (k == -d || (k != d && prev[k - 1 + o] < prev[k + 1 + o])) ? k + 1 : k - 1;
            int prevX = prev[prevK + o];
            int prevY = prevX - prevK;
            while (bx > prevX && by > prevY) { rev.Add((Op.Equal, ao + bx - 1, bo + by - 1)); bx--; by--; }
            if (bx == prevX) rev.Add((Op.Insert, -1, bo + by - 1));
            else rev.Add((Op.Delete, ao + bx - 1, -1));
            bx = prevX;
            by = prevY;
        }
        while (bx > 0 && by > 0) { rev.Add((Op.Equal, ao + bx - 1, bo + by - 1)); bx--; by--; }
        rev.Reverse();
        return rev;
    }
}
