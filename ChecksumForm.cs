using System.Security.Cryptography;
using System.Text;

namespace FileCommander;

/// <summary>MD5 / SHA-1 / SHA-256 / SHA-512 checksums with verify field and save.</summary>
public class ChecksumForm : Form
{
    readonly List<string> files = new();
    readonly string baseDir;
    readonly ComboBox cAlg;
    readonly TextBox tOut, tCompare;
    readonly Label lblMatch, status;
    CancellationTokenSource cts;
    List<string> hashes = new();

    public ChecksumForm(List<string> selection)
    {
        baseDir = Path.GetDirectoryName(selection[0]) ?? "";
        foreach (var s in selection)
        {
            if (Directory.Exists(s))
            {
                try { files.AddRange(Directory.EnumerateFiles(s, "*", Util.Recursive)); } catch { }
            }
            else files.Add(s);
        }

        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = Fmt("Checksums  ({0} files)", files.Count);
        ClientSize = new Size(860, 460);
        StartPosition = FormStartPosition.CenterParent;
        Icon = AppIcon.Create();

        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8, 8, 8, 0) };
        cAlg = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
        cAlg.Items.AddRange(new object[] { "MD5", "SHA-1", "SHA-256", "SHA-512" });
        cAlg.SelectedIndex = 2;
        cAlg.SelectedIndexChanged += (s, e) => Compute();
        top.Controls.Add(new Label { Text = Tr("Algorithm:"), AutoSize = true, Margin = new Padding(3, 7, 3, 3) });
        top.Controls.Add(cAlg);
        top.Controls.Add(new Label { Text = Tr("   Verify against:"), AutoSize = true, Margin = new Padding(3, 7, 3, 3) });
        tCompare = new TextBox { Width = 420 };
        tCompare.TextChanged += (s, e) => CheckMatch();
        top.Controls.Add(tCompare);
        lblMatch = new Label { AutoSize = true, Margin = new Padding(6, 7, 3, 3), Font = new Font(Font, FontStyle.Bold) };
        top.Controls.Add(lblMatch);

        tOut = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Both,
            WordWrap = false,
            Font = Util.MonoFont(9.75f),
            BackColor = SystemColors.Window
        };

        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(6, 4, 6, 6) };
        var bClose = new Button { Text = Tr("Close"), AutoSize = true, MinimumSize = new Size(90, 28) };
        var bSave = new Button { Text = Tr("Save…"), AutoSize = true, MinimumSize = new Size(90, 28) };
        var bCopy = new Button { Text = Tr("Copy"), AutoSize = true, MinimumSize = new Size(90, 28) };
        bClose.Click += (s, e) => Close();
        bCopy.Click += (s, e) => { if (tOut.Text.Length > 0) Clipboard.SetText(tOut.Text); };
        bSave.Click += (s, e) => Save();
        status = new Label { AutoSize = true, Margin = new Padding(3, 9, 20, 3) };
        bottom.Controls.AddRange(new Control[] { bClose, bSave, bCopy, status });

        Controls.Add(tOut);
        Controls.Add(top);
        Controls.Add(bottom);
        CancelButton = bClose;
        ResumeLayout(false);
        PerformLayout();
        ThemeManager.Apply(this);
        Shown += (s, e) => Compute();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        cts?.Cancel();
        base.OnFormClosing(e);
    }

    static HashAlgorithm Create(string alg) => alg switch
    {
        "MD5" => MD5.Create(),
        "SHA-1" => SHA1.Create(),
        "SHA-512" => SHA512.Create(),
        _ => SHA256.Create()
    };

    async void Compute()
    {
        cts?.Cancel();
        var my = cts = new CancellationTokenSource();
        var ct = my.Token;
        string alg = (string)cAlg.SelectedItem;
        tOut.Text = "";
        lblMatch.Text = "";
        status.Text = Tr("Computing…");
        var lines = new List<string>();
        var hs = new List<string>();
        var progress = new Progress<int>(i => { if (!ct.IsCancellationRequested) status.Text = Fmt("Computing… {0}/{1}", i, files.Count); });
        IProgress<int> rep = progress;
        try
        {
            await Task.Run(() =>
            {
                for (int i = 0; i < files.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    rep.Report(i + 1);
                    string f = files[i];
                    string rel = Path.GetRelativePath(baseDir, f);
                    try
                    {
                        using var h = Create(alg);
                        using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.SequentialScan);
                        string hash = Convert.ToHexString(h.ComputeHash(fs)).ToLowerInvariant();
                        hs.Add(hash);
                        lines.Add($"{hash} *{rel}");
                    }
                    catch (Exception ex) { lines.Add($"ERROR {rel}: {ex.Message}"); }
                }
            }, ct);
        }
        catch (OperationCanceledException) { return; }
        if (my != cts || IsDisposed) return;
        hashes = hs;
        tOut.Text = string.Join(Environment.NewLine, lines);
        status.Text = Fmt("{0}: {1} file(s)", alg, hs.Count);
        CheckMatch();
    }

    void CheckMatch()
    {
        string q = tCompare.Text.Trim().ToLowerInvariant();
        if (q.Length == 0) { lblMatch.Text = ""; return; }
        bool ok = hashes.Contains(q);
        lblMatch.Text = ok ? Tr("✔ Match") : Tr("✘ No match");
        lblMatch.ForeColor = ok ? ThemeManager.Current.Green : ThemeManager.Current.Red;
    }

    void Save()
    {
        string ext = ((string)cAlg.SelectedItem).Replace("-", "").ToLowerInvariant();
        using var d = new SaveFileDialog
        {
            InitialDirectory = baseDir,
            FileName = (files.Count == 1 ? Path.GetFileName(files[0]) : "checksums") + "." + ext,
            Filter = "Checksum file|*." + ext + "|All files|*.*"
        };
        if (d.ShowDialog(this) == DialogResult.OK)
            File.WriteAllText(d.FileName, tOut.Text + Environment.NewLine, new UTF8Encoding(false));
    }
}
