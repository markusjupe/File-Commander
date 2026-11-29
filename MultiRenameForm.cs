using System.Globalization;
using System.Text.RegularExpressions;

namespace FileCommander;

/// <summary>Ctrl+M: batch rename with masks, counter, search/replace (regex), case conversion and undo.</summary>
public class MultiRenameForm : Form
{
    static readonly Regex TokenRx = new(@"\[(N|E|C|P|YMD|hms|Y|M|D)(?:(\d+)(?:-(\d*))?)?\]", RegexOptions.Compiled);

    List<string> paths;
    readonly TextBox tName, tExt, tSearch, tReplace;
    readonly CheckBox cRegex;
    readonly ComboBox cCase;
    readonly NumericUpDown nStart, nStep, nDigits;
    readonly ListView lv;
    readonly Label info;
    readonly Button bRename, bUndo;
    List<(string oldPath, string newName, string error)> preview = new();
    List<(string from, string to)> undo = new();
    TextBox lastMaskBox;

    public MultiRenameForm(List<string> paths)
    {
        this.paths = paths;
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = Fmt("Multi-Rename  ({0} items)", paths.Count);
        ClientSize = new Size(940, 640);
        MinimumSize = new Size(700, 450);
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        Icon = AppIcon.Create();

        var grid = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 4, Padding = new Padding(8, 8, 8, 0) };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
        tName = new TextBox { Dock = DockStyle.Fill, Text = "[N]" };
        tExt = new TextBox { Dock = DockStyle.Fill, Text = "[E]" };
        tSearch = new TextBox { Dock = DockStyle.Fill };
        tReplace = new TextBox { Dock = DockStyle.Fill };
        lastMaskBox = tName;
        tName.Enter += (s, e) => lastMaskBox = tName;
        tExt.Enter += (s, e) => lastMaskBox = tExt;
        grid.Controls.Add(Lbl(Tr("Name mask:")), 0, 0); grid.Controls.Add(tName, 1, 0);
        grid.Controls.Add(Lbl(Tr("Extension:")), 2, 0); grid.Controls.Add(tExt, 3, 0);
        grid.Controls.Add(Lbl(Tr("Search for:")), 0, 1); grid.Controls.Add(tSearch, 1, 1);
        grid.Controls.Add(Lbl(Tr("Replace with:")), 2, 1); grid.Controls.Add(tReplace, 3, 1);

        var tokens = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = Padding.Empty };
        tokens.Controls.Add(new Label { Text = Tr("Insert:"), AutoSize = true, Margin = new Padding(3, 7, 3, 3) });
        foreach (var (tok, tip) in new[]
                 {
                     ("[N]", Tr("Name")), ("[N1-3]", Tr("Characters 1-3 of name")), ("[N5-]", Tr("Name from char 5")),
                     ("[E]", Tr("Extension")), ("[C]", Tr("Counter")), ("[P]", Tr("Parent folder")),
                     ("[YMD]", Tr("Modified date yyyyMMdd")), ("[hms]", Tr("Modified time HHmmss")),
                     ("[Y]", Tr("Year")), ("[M]", Tr("Month")), ("[D]", Tr("Day"))
                 })
        {
            var b = new Button { Text = tok, AutoSize = true, MinimumSize = new Size(40, 25), Margin = new Padding(1, 3, 1, 3) };
            new ToolTip().SetToolTip(b, tip);
            b.Click += (s, e) =>
            {
                var box = lastMaskBox;
                int pos = box.SelectionStart;
                box.Text = box.Text.Remove(pos, box.SelectionLength).Insert(pos, tok);
                box.SelectionStart = pos + tok.Length;
                box.Focus();
            };
            tokens.Controls.Add(b);
        }
        grid.Controls.Add(tokens, 0, 2);
        grid.SetColumnSpan(tokens, 4);

        var opts = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = Padding.Empty };
        cRegex = new CheckBox { Text = Tr("Regular expressions"), AutoSize = true, Margin = new Padding(3, 7, 14, 3) };
        cCase = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 170 };
        cCase.Items.AddRange(new object[] { Tr("Unchanged"), Tr("lowercase"), Tr("UPPERCASE"), Tr("First Letter Of Each Word"), Tr("First letter only") });
        cCase.SelectedIndex = 0;
        nStart = new NumericUpDown { Minimum = 0, Maximum = 999999, Value = 1, Width = 70 };
        nStep = new NumericUpDown { Minimum = 1, Maximum = 1000, Value = 1, Width = 55 };
        nDigits = new NumericUpDown { Minimum = 1, Maximum = 10, Value = 1, Width = 50 };
        opts.Controls.Add(cRegex);
        opts.Controls.Add(new Label { Text = Tr("Case:"), AutoSize = true, Margin = new Padding(3, 7, 3, 3) });
        opts.Controls.Add(cCase);
        opts.Controls.Add(new Label { Text = Tr("    Counter [C]  start:"), AutoSize = true, Margin = new Padding(3, 7, 3, 3) });
        opts.Controls.Add(nStart);
        opts.Controls.Add(new Label { Text = Tr("step:"), AutoSize = true, Margin = new Padding(3, 7, 3, 3) });
        opts.Controls.Add(nStep);
        opts.Controls.Add(new Label { Text = Tr("digits:"), AutoSize = true, Margin = new Padding(3, 7, 3, 3) });
        opts.Controls.Add(nDigits);
        grid.Controls.Add(opts, 0, 3);
        grid.SetColumnSpan(opts, 4);

        lv = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, GridLines = true };
        lv.Columns.Add(Tr("Old name"), LogicalToDeviceUnits(380));
        lv.Columns.Add(Tr("New name"), LogicalToDeviceUnits(380));
        lv.Columns.Add(Tr("Status"), LogicalToDeviceUnits(140));

        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(6, 4, 6, 6) };
        var bClose = new Button { Text = Tr("Close"), AutoSize = true, MinimumSize = new Size(90, 28), DialogResult = DialogResult.Cancel };
        bRename = new Button { Text = Tr("Rename"), AutoSize = true, MinimumSize = new Size(100, 28) };
        bUndo = new Button { Text = Tr("Undo"), AutoSize = true, MinimumSize = new Size(90, 28), Enabled = false };
        var bReset = new Button { Text = Tr("Reset"), AutoSize = true, MinimumSize = new Size(80, 28) };
        bRename.Click += (s, e) => DoRename();
        bUndo.Click += (s, e) => DoUndo();
        bReset.Click += (s, e) =>
        {
            tName.Text = "[N]"; tExt.Text = "[E]"; tSearch.Text = tReplace.Text = "";
            cRegex.Checked = false; cCase.SelectedIndex = 0; nStart.Value = 1; nStep.Value = 1; nDigits.Value = 1;
        };
        info = new Label { AutoSize = true, Margin = new Padding(3, 9, 20, 3) };
        bottom.Controls.AddRange(new Control[] { bClose, bRename, bUndo, bReset, info });

        Controls.Add(lv);
        Controls.Add(grid);
        Controls.Add(bottom);
        CancelButton = bClose;
        ResumeLayout(false);
        PerformLayout();
        ThemeManager.Apply(this);

        foreach (var c in new Control[] { tName, tExt, tSearch, tReplace }) c.TextChanged += (s, e) => UpdatePreview();
        cRegex.CheckedChanged += (s, e) => UpdatePreview();
        cCase.SelectedIndexChanged += (s, e) => UpdatePreview();
        foreach (var n in new[] { nStart, nStep, nDigits }) n.ValueChanged += (s, e) => UpdatePreview();
        UpdatePreview();
    }

    static Label Lbl(string t) => new() { Text = t, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 3, 3) };

    static string Sub(string s, Match m)
    {
        if (!m.Groups[2].Success) return s;
        int start = int.Parse(m.Groups[2].Value);
        int end = m.Groups[3].Success
            ? (m.Groups[3].Value.Length == 0 ? s.Length : int.Parse(m.Groups[3].Value))
            : start;
        start = Math.Max(1, start);
        end = Math.Min(s.Length, end);
        return end >= start ? s.Substring(start - 1, end - start + 1) : "";
    }

    string BuildName(string path, int idx)
    {
        bool isDir = Directory.Exists(path);
        string name = Path.GetFileName(path);
        string bn = name, ext = "";
        if (!isDir)
        {
            int i = name.LastIndexOf('.');
            if (i > 0) { bn = name[..i]; ext = name[(i + 1)..]; }
        }
        DateTime mt = isDir ? Directory.GetLastWriteTime(path) : File.GetLastWriteTime(path);
        string parent = Path.GetFileName(Path.GetDirectoryName(path) ?? "") ?? "";
        long counter = (long)nStart.Value + idx * (long)nStep.Value;
        string cnt = counter.ToString().PadLeft((int)nDigits.Value, '0');

        string Expand(string mask) => TokenRx.Replace(mask, m => m.Groups[1].Value switch
        {
            "N" => Sub(bn, m),
            "E" => Sub(ext, m),
            "C" => cnt,
            "P" => Sub(parent, m),
            "YMD" => mt.ToString("yyyyMMdd"),
            "hms" => mt.ToString("HHmmss"),
            "Y" => mt.ToString("yyyy"),
            "M" => mt.ToString("MM"),
            "D" => mt.ToString("dd"),
            _ => m.Value
        });

        string newBase = Expand(tName.Text);
        string newExt = Expand(tExt.Text);
        string full = newExt.Length > 0 ? newBase + "." + newExt : newBase;

        if (tSearch.Text.Length > 0)
            full = cRegex.Checked
                ? Regex.Replace(full, tSearch.Text, tReplace.Text)
                : full.Replace(tSearch.Text, tReplace.Text, StringComparison.OrdinalIgnoreCase);

        full = cCase.SelectedIndex switch
        {
            1 => full.ToLowerInvariant(),
            2 => full.ToUpperInvariant(),
            3 => CultureInfo.CurrentCulture.TextInfo.ToTitleCase(full.ToLower()),
            4 => full.Length > 0 ? char.ToUpper(full[0]) + full[1..].ToLower() : full,
            _ => full
        };
        return full.Trim();
    }

    void UpdatePreview()
    {
        preview = new List<(string, string, string)>();
        var invalid = Path.GetInvalidFileNameChars();
        string regexError = null;
        for (int i = 0; i < paths.Count; i++)
        {
            string p = paths[i];
            string nn, err = null;
            try { nn = BuildName(p, i); }
            catch (ArgumentException ex) { nn = Path.GetFileName(p); err = Tr("Regex error"); regexError = ex.Message; }
            if (err == null)
            {
                if (nn.Length == 0) err = Tr("Empty name");
                else if (nn.IndexOfAny(invalid) >= 0) err = Tr("Invalid character");
            }
            preview.Add((p, nn, err));
        }
        // duplicates & collisions
        var targets = preview.GroupBy(x => Path.Combine(Path.GetDirectoryName(x.oldPath)!, x.newName), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1).SelectMany(g => g).Select(x => x.oldPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var sources = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < preview.Count; i++)
        {
            var (op, nn, err) = preview[i];
            if (err != null) continue;
            string target = Path.Combine(Path.GetDirectoryName(op)!, nn);
            if (targets.Contains(op)) err = Tr("Duplicate name");
            else if (!sources.Contains(target) && (File.Exists(target) || Directory.Exists(target))) err = Tr("Already exists");
            preview[i] = (op, nn, err);
        }

        lv.BeginUpdate();
        lv.Items.Clear();
        int changes = 0, errors = 0;
        foreach (var (op, nn, err) in preview)
        {
            string old = Path.GetFileName(op);
            bool changed = old != nn;
            if (changed) changes++;
            if (err != null) errors++;
            var it = new ListViewItem(new[] { old, nn, err ?? (changed ? "" : Tr("unchanged")) });
            var t = ThemeManager.Current;
            it.ForeColor = err != null ? t.Red : changed ? t.Blue : t.GrayText;
            lv.Items.Add(it);
        }
        lv.EndUpdate();
        info.Text = regexError != null ? Tr("Regex: ") + regexError : Fmt("{0} to rename, {1} error(s)", changes, errors);
        info.ForeColor = errors > 0 ? ThemeManager.Current.Red : ThemeManager.Current.Fore;
        bRename.Enabled = changes > 0 && errors == 0;
    }

    static void MovePath(string a, string b)
    {
        if (Directory.Exists(a)) Directory.Move(a, b); else File.Move(a, b);
    }

    /// <summary>Two-phase rename (via temp names) so that swaps like a→b, b→a work.</summary>
    List<(string from, string to)> RenameAll(List<(string from, string to)> ops, out string error)
    {
        error = null;
        var done = new List<(string from, string to)>();
        var temps = new List<(string orig, string tmp, string final)>();
        try
        {
            foreach (var (from, to) in ops)
            {
                string tmp = Path.Combine(Path.GetDirectoryName(from)!, "~fcren_" + Guid.NewGuid().ToString("N")[..12]);
                MovePath(from, tmp);
                temps.Add((from, tmp, to));
            }
            foreach (var t in temps.ToList())
            {
                MovePath(t.tmp, t.final);
                done.Add((t.orig, t.final));
                temps.Remove(t);
            }
        }
        catch (Exception ex)
        {
            error = ex.Message;
            foreach (var t in temps) { try { MovePath(t.tmp, t.orig); } catch { } }
        }
        return done;
    }

    void DoRename()
    {
        var ops = preview.Where(x => x.error == null && Path.GetFileName(x.oldPath) != x.newName)
            .Select(x => (x.oldPath, Path.Combine(Path.GetDirectoryName(x.oldPath)!, x.newName))).ToList();
        if (ops.Count == 0) return;
        var done = RenameAll(ops, out string error);
        undo = done.Select(d => (d.to, d.from)).ToList();
        var map = done.ToDictionary(d => d.from, d => d.to, StringComparer.OrdinalIgnoreCase);
        paths = paths.Select(p => map.TryGetValue(p, out var n) ? n : p).ToList();
        bUndo.Enabled = undo.Count > 0;
        if (error != null)
            MessageBox.Show(this, Fmt("Renaming stopped: {0}\n\n{1} item(s) were renamed.", error, done.Count), Tr("Multi-Rename"),
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        tName.Text = "[N]";
        tExt.Text = "[E]";
        tSearch.Text = "";
        UpdatePreview();
        info.Text = Fmt("{0} item(s) renamed.", done.Count);
    }

    void DoUndo()
    {
        if (undo.Count == 0) return;
        var done = RenameAll(undo, out string error);
        var map = done.ToDictionary(d => d.from, d => d.to, StringComparer.OrdinalIgnoreCase);
        paths = paths.Select(p => map.TryGetValue(p, out var n) ? n : p).ToList();
        undo.Clear();
        bUndo.Enabled = false;
        if (error != null) MessageBox.Show(this, Tr("Undo failed: ") + error, Tr("Multi-Rename"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        UpdatePreview();
        info.Text = Fmt("{0} item(s) restored.", done.Count);
    }
}
