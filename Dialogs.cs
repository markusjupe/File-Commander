using System.Text.Json;

namespace FileCommander;

public class AppSettings
{
    public List<string> LeftTabs { get; set; } = new();
    public List<string> RightTabs { get; set; } = new();
    public int LeftActiveTab { get; set; }
    public int RightActiveTab { get; set; }
    public bool LeftActive { get; set; } = true;
    public List<string> Favorites { get; set; } = new();
    public bool ShowHidden { get; set; }
    public bool PanelTiles { get; set; }   // tile view with image previews
    public bool? DarkMode { get; set; }   // null = follow Windows setting
    public bool HoverPreview { get; set; } = true;
    public string Editor { get; set; } = "notepad.exe";
    public int X { get; set; }
    public int Y { get; set; }
    public int W { get; set; }
    public int H { get; set; }
    public bool Maximized { get; set; }
    public string Language { get; set; }   // "en" | "de"; null = follow Windows
    public float FontSize { get; set; } = 9f;   // UI font size in points (8-12)
    public RemoteProfile Remote { get; set; } = new();   // last SFTP / SCP connection

    public static string FolderPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "File-Commander");

    public static string FilePath => Path.Combine(FolderPath, "settings.json");

    /// <summary>Location used before the rename to File-Commander; its settings are copied once.</summary>
    static string LegacyFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FileCommander", "settings.json");

    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static AppSettings Load()
    {
        try
        {
            if (!File.Exists(FilePath) && File.Exists(LegacyFilePath))
            {
                Directory.CreateDirectory(FolderPath);
                File.Copy(LegacyFilePath, FilePath);
            }
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        }
        catch { }
        return new AppSettings();
    }

    /// <summary>Reads a settings file for import. Throws if the file is not a valid settings file.</summary>
    public static AppSettings ReadFrom(string path) =>
        JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path))
        ?? throw new InvalidDataException("empty settings file");

    /// <summary>Copies the current settings to <paramref name="path"/> (for export).</summary>
    public void ExportTo(string path)
    {
        Save();
        File.Copy(FilePath, path, true);
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(FolderPath);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOptions));
        }
        catch { }
    }
}

static class InputDialog
{
    public static string Show(IWin32Window owner, string title, string prompt, string value, bool selectBaseName = false)
    {
        using var f = new Form();
        f.SuspendLayout();
        f.AutoScaleDimensions = new SizeF(96F, 96F);
        f.AutoScaleMode = AutoScaleMode.Dpi;
        f.Text = title;
        f.FormBorderStyle = FormBorderStyle.FixedDialog;
        f.MaximizeBox = f.MinimizeBox = false;
        f.ShowInTaskbar = false;
        f.ShowIcon = false;
        f.StartPosition = FormStartPosition.CenterParent;
        f.ClientSize = new Size(560, 116);

        var lbl = new Label { Text = prompt, AutoEllipsis = true, Location = new Point(12, 12), Size = new Size(536, 20) };
        var tb = new TextBox { Text = value ?? "", Location = new Point(12, 36), Size = new Size(536, 23) };
        var ok = new Button { Text = Tr("OK"), DialogResult = DialogResult.OK, Location = new Point(372, 76), Size = new Size(84, 28) };
        var cancel = new Button { Text = Tr("Cancel"), DialogResult = DialogResult.Cancel, Location = new Point(464, 76), Size = new Size(84, 28) };
        f.Controls.AddRange(new Control[] { lbl, tb, ok, cancel });
        f.AcceptButton = ok;
        f.CancelButton = cancel;
        f.ResumeLayout(false);
        f.Shown += (s, e) =>
        {
            tb.Focus();
            int dot = tb.Text.LastIndexOf('.');
            if (selectBaseName && dot > 0) tb.Select(0, dot); else tb.SelectAll();
        };
        ThemeManager.Apply(f);
        return f.ShowDialog(owner) == DialogResult.OK ? tb.Text : null;
    }
}

static class ChoiceDialog
{
    /// <summary>Returns the index of the clicked button, or -1 if closed.</summary>
    public static int Show(IWin32Window owner, string title, string text, params string[] buttons)
    {
        using var f = new Form();
        f.SuspendLayout();
        f.AutoScaleDimensions = new SizeF(96F, 96F);
        f.AutoScaleMode = AutoScaleMode.Dpi;
        f.Text = title;
        f.FormBorderStyle = FormBorderStyle.FixedDialog;
        f.MaximizeBox = f.MinimizeBox = false;
        f.ShowInTaskbar = false;
        f.ShowIcon = false;
        f.StartPosition = FormStartPosition.CenterParent;
        f.AutoSize = true;
        f.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        f.Padding = new Padding(0, 0, 12, 12);

        var table = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = 2,
            Location = new Point(12, 12)
        };
        var lbl = new Label
        {
            Text = text,
            AutoSize = true,
            MaximumSize = new Size(620, 0),
            Margin = new Padding(0, 0, 0, 14),
            Font = Util.MonoFont(9f)
        };
        var flow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
            MaximumSize = new Size(640, 0),
            Margin = Padding.Empty
        };
        int result = -1;
        Button first = null, last = null;
        for (int i = 0; i < buttons.Length; i++)
        {
            int idx = i;
            var b = new Button { Text = buttons[i], AutoSize = true, MinimumSize = new Size(90, 28) };
            b.Click += (s, e) => { result = idx; f.Close(); };
            flow.Controls.Add(b);
            first ??= b;
            last = b;
        }
        f.AcceptButton = first;
        f.CancelButton = last;
        table.Controls.Add(lbl, 0, 0);
        table.Controls.Add(flow, 0, 1);
        f.Controls.Add(table);
        f.ResumeLayout(false);
        f.PerformLayout();
        ThemeManager.Apply(f);
        f.ShowDialog(owner);
        return result;
    }
}

class TextForm : Form
{
    public TextForm(string title, string text, Size size)
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = title;
        ClientSize = size;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        KeyPreview = true;
        var tb = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Both,
            WordWrap = false,
            Dock = DockStyle.Fill,
            Font = Util.MonoFont(10f),
            Text = text,
            BackColor = SystemColors.Window
        };
        Controls.Add(tb);
        ResumeLayout(false);
        ThemeManager.Apply(this);
        KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) Close(); };
        Shown += (s, e) => tb.Select(0, 0);
    }
}

static class AppInfo
{
    static readonly System.Reflection.Assembly Asm = typeof(AppInfo).Assembly;

    public static string Version => Asm.GetName().Version?.ToString(3) ?? "1.0.0";

}

class AboutForm : Form
{
    public AboutForm()
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = Tr("About File Commander");
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(460, 290);
        Icon = AppIcon.Create();

        var logo = new PictureBox
        {
            Image = AppIcon.CreateBitmap(LogicalToDeviceUnits(72)),
            SizeMode = PictureBoxSizeMode.CenterImage,
            Location = new Point(24, 26),
            Size = new Size(80, 80),
            BackColor = Color.Transparent
        };
        var title = new Label
        {
            Text = "File Commander",
            Font = new Font("Segoe UI Semibold", 18f),
            AutoSize = true,
            Location = new Point(120, 24)
        };
        var version = new Label
        {
            Text = Fmt("Version {0}", AppInfo.Version),
            Font = new Font("Segoe UI", 11f),
            AutoSize = true,
            Location = new Point(123, 66)
        };
        var desc = new Label
        {
            Text = "Dual-panel file manager for Windows\n" +
                   $".NET {Environment.Version}  ·  {(Environment.Is64BitProcess ? "64-bit" : "32-bit")}  ·  Windows {Environment.OSVersion.Version.Build}",
            AutoSize = true,
            Location = new Point(123, 148),
            Tag = "dim"
        };
        var settingsLink = new LinkLabel
        {
            Text = Tr("Open settings folder"),
            AutoSize = true,
            Location = new Point(123, 200)
        };
        settingsLink.LinkClicked += (s, e) =>
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(AppSettings.FilePath)!);
                System.Diagnostics.Process.Start("explorer.exe", "\"" + Path.GetDirectoryName(AppSettings.FilePath) + "\"");
            }
            catch { }
        };
        var ok = new Button { Text = Tr("OK"), DialogResult = DialogResult.OK, Size = new Size(96, 30), Location = new Point(340, 244) };
        Controls.AddRange(new Control[] { logo, title, version, desc, settingsLink, ok });
        AcceptButton = ok;
        CancelButton = ok;
        ResumeLayout(false);
        ThemeManager.Apply(this);
        var t = ThemeManager.Current;
        settingsLink.LinkColor = settingsLink.ActiveLinkColor = t.Blue;
        settingsLink.VisitedLinkColor = t.Blue;
    }
}
