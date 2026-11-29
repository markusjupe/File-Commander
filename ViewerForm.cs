using System.Text;

namespace FileCommander;

/// <summary>F3 lister: text (with encoding choice), hex dump, images. N/P = next/previous file.</summary>
public class ViewerForm : Form
{
    enum Mode { Text, Hex, Image }

    static readonly HashSet<string> ImageExt = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".jfif", ".bmp", ".gif", ".ico", ".tif", ".tiff", ".heic", ".heif", ".hif", ".webp", ".avif" };
    const long MaxText = 64L << 20, MaxHex = 4L << 20;

    readonly List<string> files;
    int index;
    string path;
    string content = "";
    Mode mode;

    readonly TextBox text;
    readonly PictureBox pic;
    readonly ToolStripButton bText, bHex, bImage, bWrap;
    readonly ToolStripComboBox cEnc;
    readonly ToolStripTextBox tFind;
    readonly ToolStripLabel info;

    public ViewerForm(string file, List<string> siblings)
    {
        files = siblings ?? new List<string>();
        index = files.FindIndex(x => Util.SamePath(x, file));
        if (index < 0) { files = new List<string> { file }; index = 0; }

        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(1120, 760);
        StartPosition = FormStartPosition.WindowsDefaultLocation;
        KeyPreview = true;
        Icon = AppIcon.Create();

        text = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Both,
            WordWrap = false,
            Dock = DockStyle.Fill,
            Font = Util.MonoFont(10f),
            MaxLength = 0,
            BackColor = SystemColors.Window,
            HideSelection = false
        };
        pic = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, Visible = false, BackColor = Color.FromArgb(45, 45, 48) };

        var bar = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden };
        bText = new ToolStripButton(Tr("Text [1]"));
        bHex = new ToolStripButton(Tr("Hex [3]"));
        bImage = new ToolStripButton(Tr("Image [4]"));
        bWrap = new ToolStripButton(Tr("Wrap [W]"));
        bText.Click += (s, e) => SetMode(Mode.Text);
        bHex.Click += (s, e) => SetMode(Mode.Hex);
        bImage.Click += (s, e) => SetMode(Mode.Image);
        bWrap.Click += (s, e) => ToggleWrap();
        cEnc = new ToolStripComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AutoSize = false, Width = 140, ToolTipText = Tr("Text encoding") };
        cEnc.Items.AddRange(new object[] { Tr("Auto"), "UTF-8", "Windows-1252 (ANSI)", "OEM 850 (DOS)", "UTF-16 LE" });
        cEnc.SelectedIndex = 0;
        cEnc.SelectedIndexChanged += (s, e) => { if (mode == Mode.Text) Render(); };
        tFind = new ToolStripTextBox { AutoSize = false, Width = 140, ToolTipText = Tr("Find text (Ctrl+F, Enter / F3 = next)"), BorderStyle = BorderStyle.FixedSingle };
        tFind.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; FindNext(); } };
        var bFind = new ToolStripButton(Tr("Find next")) { Tag = new IconSpec(Glyph.Find), DisplayStyle = ToolStripItemDisplayStyle.Image, ToolTipText = Tr("Find next (F3)") };
        bFind.Click += (s, e) => FindNext();
        var bPrev = new ToolStripButton(Tr("Previous")) { Tag = new IconSpec(Glyph.Back), ToolTipText = Tr("Previous image (←)   ·   previous file (P)") };
        var bNext = new ToolStripButton(Tr("Next")) { Tag = new IconSpec(Glyph.Forward), ToolTipText = Tr("Next image (→)   ·   next file (N)"), TextImageRelation = TextImageRelation.TextBeforeImage };
        bPrev.Click += (s, e) => { if (mode == Mode.Image) StepImage(-1); else Step(-1); };
        bNext.Click += (s, e) => { if (mode == Mode.Image) StepImage(1); else Step(1); };
        var bDelete = new ToolStripButton(Tr("Delete")) { Tag = new IconSpec(Glyph.Delete, IconTint.Red), ToolTipText = Tr("Delete this file to the Recycle Bin (Del)   ·   Shift+Del = permanently") };
        bDelete.Click += (s, e) => DeleteCurrent((ModifierKeys & Keys.Shift) != 0);
        info = new ToolStripLabel { Alignment = ToolStripItemAlignment.Right, Tag = "dim" };
        bar.Items.AddRange(new ToolStripItem[]
        {
            bText, bHex, bImage, new ToolStripSeparator(), bWrap, cEnc,
            new ToolStripSeparator(), tFind, bFind, new ToolStripSeparator(), bPrev, bNext, new ToolStripSeparator(), bDelete, info
        });

        Controls.Add(text);
        Controls.Add(pic);
        Controls.Add(bar);
        ResumeLayout(false);
        PerformLayout();
        ThemeManager.Apply(this);
        LoadFile();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        bool typing = tFind.Focused;
        switch (e.KeyCode)
        {
            case Keys.Escape: Close(); break;
            case Keys.F3: FindNext(); break;
            case Keys.F when e.Control: tFind.Focus(); tFind.SelectAll(); break;
            case Keys.D1 when !typing: SetMode(Mode.Text); break;
            case Keys.D3 when !typing: SetMode(Mode.Hex); break;
            case Keys.D4 when !typing: SetMode(Mode.Image); break;
            case Keys.W when !typing && !e.Control: ToggleWrap(); break;
            case Keys.N when !typing && !e.Control: Step(1); break;
            case Keys.P when !typing && !e.Control: Step(-1); break;
            default: return;
        }
        e.Handled = true;
        e.SuppressKeyPress = true;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (!tFind.Focused)
        {
            if (mode == Mode.Image)
            {
                switch (keyData)
                {
                    case Keys.Left: case Keys.Up: case Keys.PageUp: case Keys.Back: StepImage(-1); return true;
                    case Keys.Right: case Keys.Down: case Keys.PageDown: case Keys.Space: StepImage(1); return true;
                    case Keys.Home: JumpImage(true); return true;
                    case Keys.End: JumpImage(false); return true;
                }
            }
            switch (keyData)
            {
                case Keys.Delete: DeleteCurrent(false); return true;
                case Keys.Shift | Keys.Delete: DeleteCurrent(true); return true;
            }
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    // ---------- image browsing ----------
    int ImageCount => files.Count(f => ImagePreview.IsImage(f));
    int ImagePosition => files.Take(index + 1).Count(f => ImagePreview.IsImage(f));

    void StepImage(int dir)
    {
        for (int i = index + dir; i >= 0 && i < files.Count; i += dir)
        {
            if (!ImagePreview.IsImage(files[i])) continue;
            index = i;
            LoadFile();
            return;
        }
        System.Media.SystemSounds.Beep.Play();
    }

    void JumpImage(bool first)
    {
        int i = first ? files.FindIndex(f => ImagePreview.IsImage(f)) : files.FindLastIndex(f => ImagePreview.IsImage(f));
        if (i >= 0 && i != index) { index = i; LoadFile(); }
    }

    // ---------- delete ----------
    static bool deleteWithoutAsking;   // "don't ask again" for the rest of the session

    void DeleteCurrent(bool permanent)
    {
        string p = path;
        if (!File.Exists(p)) return;
        bool recycle = !permanent && Util.SupportsRecycleBin(p);
        if (recycle && !deleteWithoutAsking)
        {
            int r = ChoiceDialog.Show(this, Tr("Delete"), Fmt("Move to the Recycle Bin?\n\n{0}", Path.GetFileName(p)),
                Tr("Delete"), Tr("Delete – don't ask again"), Tr("Cancel"));
            if (r == 1) deleteWithoutAsking = true;
            else if (r != 0) return;
        }
        else if (!recycle)
        {
            int r = ChoiceDialog.Show(this, Tr("Delete permanently"),
                (permanent ? "" : Tr("This location has no Recycle Bin.\n\n")) + Fmt("PERMANENTLY delete?\n\n{0}\n\nThis cannot be undone.", p),
                Tr("Delete permanently"), Tr("Cancel"));
            if (r != 0) return;
        }

        bool wasImage = mode == Mode.Image;
        pic.Image?.Dispose();
        pic.Image = null;
        try
        {
            if (recycle) Native.RecycleFiles(new[] { p }, Handle);
            else { Util.ClearAttributes(p); File.Delete(p); }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, Tr("Delete"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        if (File.Exists(p)) { Render(); return; } // failed or cancelled

        files.RemoveAt(index);
        if (files.Count == 0) { Close(); return; }

        // continue with the next image (or file), else the previous one
        int next = -1;
        if (wasImage)
        {
            for (int i = index; i < files.Count && next < 0; i++) if (ImagePreview.IsImage(files[i])) next = i;
            for (int i = index - 1; i >= 0 && next < 0; i--) if (ImagePreview.IsImage(files[i])) next = i;
        }
        index = next >= 0 ? next : Math.Min(index, files.Count - 1);
        LoadFile();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        pic.Image?.Dispose();
        base.OnFormClosed(e);
    }

    void Step(int d)
    {
        int n = index + d;
        if (n < 0 || n >= files.Count) { System.Media.SystemSounds.Beep.Play(); return; }
        index = n;
        LoadFile();
    }

    void ToggleWrap()
    {
        text.WordWrap = !text.WordWrap;
        bWrap.Checked = text.WordWrap;
    }

    void LoadFile()
    {
        path = files[index];
        if (ImagePreview.IsImage(path))
        {
            Text = Fmt("{0}  –  Viewer  (image {1} of {2})   ← → browse · Del delete", Path.GetFileName(path), ImagePosition, ImageCount);
            SetMode(Mode.Image);
            return;
        }
        Text = Fmt("{0}  –  Viewer  ({1}/{2})", Path.GetFileName(path), index + 1, files.Count);
        if (ImageExt.Contains(Path.GetExtension(path))) SetMode(Mode.Image);
        else SetMode(Util.IsBinary(path) ? Mode.Hex : Mode.Text);
    }

    void SetMode(Mode m)
    {
        mode = m;
        bText.Checked = m == Mode.Text;
        bHex.Checked = m == Mode.Hex;
        bImage.Checked = m == Mode.Image;
        text.Visible = m != Mode.Image;
        pic.Visible = m == Mode.Image;
        Render();
    }

    void Render()
    {
        bool truncated = false;
        try
        {
            var fi = new FileInfo(path);
            string extra = "";
            switch (mode)
            {
                case Mode.Image:
                    pic.Image?.Dispose();
                    pic.Image = null;
                    try
                    {
                        using var ms = new MemoryStream(File.ReadAllBytes(path));
                        using var img = Image.FromStream(ms);
                        pic.Image = new Bitmap(img);
                        extra = $"{pic.Image.Width} × {pic.Image.Height} px   ";
                    }
                    catch
                    {
                        // HEIC / WebP / AVIF etc.: use the Windows thumbnail handler (we are on an STA UI thread)
                        pic.Image = ImagePreview.ShellThumbnail(path, 2560)
                                    ?? throw new InvalidOperationException(Tr("No decoder for this image format."));
                        extra = Tr("(preview via Windows codec)   ");
                    }
                    break;
                case Mode.Hex:
                    content = HexDump(path, out truncated);
                    text.Text = content;
                    break;
                default:
                    content = ReadText(path, out truncated);
                    text.Text = content;
                    break;
            }
            info.Text = extra + $"{Util.FormatSize(fi.Length)}   {fi.LastWriteTime:yyyy-MM-dd HH:mm:ss}" + (truncated ? "   (truncated)" : "");
        }
        catch (Exception ex)
        {
            if (mode == Mode.Image) { SetMode(Mode.Hex); return; }
            content = Tr("Error: ") + ex.Message;
            text.Text = content;
        }
        text.Select(0, 0);
    }

    string ReadText(string p, out bool truncated)
    {
        byte[] buf;
        using (var fs = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            long len = Math.Min(fs.Length, MaxText);
            truncated = fs.Length > MaxText;
            buf = new byte[len];
            fs.ReadExactly(buf);
        }
        int sel = cEnc.SelectedIndex;
        Encoding enc = sel switch
        {
            1 => new UTF8Encoding(false),
            2 => Encoding.GetEncoding(1252),
            3 => Encoding.GetEncoding(850),
            4 => Encoding.Unicode,
            _ => DetectEncoding(buf)
        };
        string s;
        using (var sr = new StreamReader(new MemoryStream(buf), enc, sel == 0))
            s = sr.ReadToEnd();
        s = s.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n").Replace('\0', '·');
        return s;
    }

    static Encoding DetectEncoding(byte[] buf)
    {
        if (buf.Length >= 2 && ((buf[0] == 0xFF && buf[1] == 0xFE) || (buf[0] == 0xFE && buf[1] == 0xFF))) return Encoding.Unicode;
        try
        {
            new UTF8Encoding(false, true).GetCharCount(buf);
            return new UTF8Encoding(false);
        }
        catch { return Encoding.GetEncoding(1252); }
    }

    static string HexDump(string p, out bool truncated)
    {
        byte[] buf;
        using (var fs = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            long len = Math.Min(fs.Length, MaxHex);
            truncated = fs.Length > MaxHex;
            buf = new byte[len];
            fs.ReadExactly(buf);
        }
        const string hex = "0123456789ABCDEF";
        var sb = new StringBuilder(buf.Length / 16 * 80 + 100);
        for (int off = 0; off < buf.Length; off += 16)
        {
            sb.Append(off.ToString("X8")).Append("  ");
            for (int j = 0; j < 16; j++)
            {
                if (off + j < buf.Length)
                {
                    byte b = buf[off + j];
                    sb.Append(hex[b >> 4]).Append(hex[b & 15]).Append(' ');
                }
                else sb.Append("   ");
                if (j == 7) sb.Append(' ');
            }
            sb.Append(' ');
            for (int j = 0; j < 16 && off + j < buf.Length; j++)
            {
                byte b = buf[off + j];
                sb.Append(b >= 32 && b < 127 ? (char)b : '.');
            }
            sb.Append("\r\n");
        }
        return sb.ToString();
    }

    void FindNext()
    {
        string q = tFind.Text;
        if (q.Length == 0 || mode == Mode.Image) return;
        int start = text.SelectionStart + (text.SelectionLength > 0 ? 1 : 0);
        int i = start < content.Length ? content.IndexOf(q, start, StringComparison.OrdinalIgnoreCase) : -1;
        if (i < 0) i = content.IndexOf(q, 0, StringComparison.OrdinalIgnoreCase);
        if (i < 0) { System.Media.SystemSounds.Beep.Play(); return; }
        text.Focus();
        text.Select(i, q.Length);
        text.ScrollToCaret();
    }
}
