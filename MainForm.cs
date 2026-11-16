using System.Collections.Specialized;
using System.Diagnostics;

namespace FileCommander;

public class MainForm : Form, IThemable
{
    ToolStripButton tbTheme;
    ToolStripMenuItem miDark;
    ContextMenuStrip ctxMenu;
    readonly FilePanel left = new(), right = new();
    FilePanel active;
    readonly SplitContainer split;
    readonly TextBox cmdBox;
    readonly Label cmdLabel;
    readonly AppSettings settings;
    readonly string[] startArgs;
    readonly List<string> cmdHistory = new();
    int cmdHistIndex;
    ToolStripMenuItem miHidden;
    ToolStripButton tbHidden;

    FilePanel Active => active ?? left;
    FilePanel Other => Active == left ? right : left;

    public MainForm(string[] args)
    {
        startArgs = args ?? Array.Empty<string>();
        settings = AppSettings.Load();
        FilePanel.ShowHidden = settings.ShowHidden;
        HoverPreviewer.Enabled = settings.HoverPreview;
        ThemeManager.Set(settings.DarkMode ?? ThemeManager.SystemPrefersDark());

        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "File Commander";
        ClientSize = new Size(1280, 800);
        MinimumSize = new Size(760, 420);
        StartPosition = FormStartPosition.CenterScreen;
        Icon = AppIcon.Create();

        split = new SplitContainer { Dock = DockStyle.Fill, SplitterWidth = 6, Orientation = Orientation.Vertical, TabStop = false };
        left.Dock = DockStyle.Fill;
        right.Dock = DockStyle.Fill;
        split.Panel1.Controls.Add(left);
        split.Panel2.Controls.Add(right);
        split.SplitterMoved += (s, e) => { if (split.Focused) Active.FocusList(); };
        split.DoubleClick += (s, e) => split.SplitterDistance = split.Width / 2;

        // command line
        cmdLabel = new Label { AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(6, 0, 2, 0), Text = ">" };
        cmdBox = new TextBox { Dock = DockStyle.Fill, Margin = new Padding(0, 3, 4, 3) };
        cmdBox.KeyDown += CmdBox_KeyDown;
        var cmdRow = new TableLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        cmdRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        cmdRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        cmdRow.Controls.Add(cmdLabel, 0, 0);
        cmdRow.Controls.Add(cmdBox, 1, 0);

        // function key bar
        var fkeys = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 34, ColumnCount = 8, RowCount = 1, Margin = Padding.Empty, Padding = new Padding(2, 1, 2, 3) };
        (string text, IconSpec icon, Action action)[] fk =
        {
            ("F2  Rename", new IconSpec(Glyph.Rename), () => Rename()),
            ("F3  View", new IconSpec(Glyph.View), () => View()),
            ("F4  Edit", new IconSpec(Glyph.Edit), () => Edit()),
            ("F5  Copy", new IconSpec(Glyph.Copy, IconTint.Accent), () => CopyMove(false)),
            ("F6  Move", new IconSpec(Glyph.Move, IconTint.Accent), () => CopyMove(true)),
            ("F7  New Folder", new IconSpec(Glyph.NewFolder, IconTint.Amber), () => MakeDir()),
            ("F8  Delete", new IconSpec(Glyph.Delete, IconTint.Red), () => Delete(false)),
            ("Alt+F4  Exit", new IconSpec(Glyph.Exit), () => Close())
        };
        for (int i = 0; i < fk.Length; i++)
        {
            fkeys.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 12.5f));
            var a = fk[i].action;
            var b = new IconButton
            {
                Text = fk[i].text,
                Icon = fk[i].icon,
                Dock = DockStyle.Fill,
                Margin = new Padding(1),
                TabStop = false,
                TextImageRelation = TextImageRelation.ImageBeforeText
            };
            b.Click += (s, e) => { a(); if (!IsDisposed) Active.FocusList(); };
            fkeys.Controls.Add(b, i, 0);
        }

        var toolbar = BuildToolbar();
        var menu = BuildMenu();
        var ctx = ctxMenu = BuildContextMenu();
        left.LV.ContextMenuStrip = ctx;
        right.LV.ContextMenuStrip = ctx;

        Controls.Add(split);
        Controls.Add(cmdRow);
        Controls.Add(fkeys);
        Controls.Add(toolbar);
        Controls.Add(menu);
        MainMenuStrip = menu;

        foreach (var p in new[] { left, right })
        {
            p.PanelActivated += (s, e) => SetActive((FilePanel)s);
            p.PathChanged += (s, e) => { if (s == Active) UpdateCmdLabel(); };
            p.FilesDropped += (files, target, move) =>
                FileOperation.Start(this, move ? OpKind.Move : OpKind.Copy, files.ToList(), target, null, RefreshBoth);
            p.InsertToCommandLine += t => { cmdBox.AppendText(t + " "); };
            p.FavoritesRequested += (s, e) => ShowFavorites();
        }

        ResumeLayout(false);
        PerformLayout();
        ThemeManager.Apply(this);
    }

    public void ApplyTheme(Theme t)
    {
        int px = Icons.Size(this);
        if (tbTheme != null)
        {
            tbTheme.Text = t.Dark ? "Light" : "Dark";
            tbTheme.ToolTipText = t.Dark ? "Switch to light mode" : "Switch to dark mode";
            tbTheme.Tag = new IconSpec(t.Dark ? Glyph.Sun : Glyph.Moon, IconTint.Amber);
            tbTheme.Image = Icons.Get((IconSpec)tbTheme.Tag, t, px);
        }
        if (miDark != null) miDark.Checked = t.Dark;
        if (ctxMenu != null) ThemeManager.ApplyItems(ctxMenu.Items, t, px);
        left.SetActive(Active == left);
        right.SetActive(Active == right);
    }

    void ToggleTheme()
    {
        bool dark = !ThemeManager.Current.Dark;
        settings.DarkMode = dark;
        settings.Save();
        ThemeManager.Set(dark);
    }

    void ShowAbout()
    {
        using var f = new AboutForm();
        f.ShowDialog(this);
    }

    // =====================================================================
    //  Lifecycle
    // =====================================================================
    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        if (settings.W > 300 && settings.H > 200)
        {
            var r = new Rectangle(settings.X, settings.Y, settings.W, settings.H);
            if (Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(r)))
            {
                StartPosition = FormStartPosition.Manual;
                Bounds = r;
            }
        }
        if (settings.Maximized) WindowState = FormWindowState.Maximized;

        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string downloads = Path.Combine(home, "Downloads");
        var lt = settings.LeftTabs.Count > 0 ? settings.LeftTabs : new List<string> { home };
        var rt = settings.RightTabs.Count > 0 ? settings.RightTabs : new List<string> { Directory.Exists(downloads) ? downloads : @"C:\" };
        int li = settings.LeftActiveTab, ri = settings.RightActiveTab;
        if (startArgs.Length > 0) { lt = new List<string> { startArgs[0] }; li = 0; }
        if (startArgs.Length > 1) { rt = new List<string> { startArgs[1] }; ri = 0; }
        left.Init(lt, li);
        right.Init(rt, ri);
        SetActive(settings.LeftActive || startArgs.Length > 0 ? left : right);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        split.SplitterDistance = split.ClientSize.Width / 2;
        Active.FocusList();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        settings.LeftTabs = left.TabPaths;
        settings.RightTabs = right.TabPaths;
        settings.LeftActiveTab = left.ActiveTab;
        settings.RightActiveTab = right.ActiveTab;
        settings.LeftActive = Active == left;
        settings.Maximized = WindowState == FormWindowState.Maximized;
        var b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        settings.X = b.X; settings.Y = b.Y; settings.W = b.Width; settings.H = b.Height;
        settings.Save();
        base.OnFormClosing(e);
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        const int WM_DEVICECHANGE = 0x219;
        if (m.Msg == WM_DEVICECHANGE)
        {
            int ev = (int)m.WParam;
            if (ev == 0x8000 || ev == 0x8004) // arrival / removal
                BeginInvoke(new Action(() => { left.RefreshDrives(); right.RefreshDrives(); }));
        }
    }

    void SetActive(FilePanel p)
    {
        active = p;
        left.SetActive(p == left);
        right.SetActive(p == right);
        UpdateCmdLabel();
    }

    void SwitchPanel()
    {
        var o = Other;
        SetActive(o);
        o.FocusList();
    }

    void UpdateCmdLabel()
    {
        string p = Active.CurrentPath;
        if (p.Length > 60) p = "…" + p[^59..];
        cmdLabel.Text = p + ">";
    }

    void RefreshBoth()
    {
        left.RefreshList();
        right.RefreshList();
    }

    void Err(string msg) => MessageBox.Show(this, msg, "File Commander", MessageBoxButtons.OK, MessageBoxIcon.Warning);

    static string Describe(List<FileItem> sel) =>
        sel.Count == 1 ? $"\"{sel[0].Name}\"" :
        $"{sel.Count} items ({sel.Count(x => !x.IsDir)} files, {sel.Count(x => x.IsDir)} folders)";

    // =====================================================================
    //  Keyboard
    // =====================================================================
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        bool inList = left.LV.Focused || right.LV.Focused;
        switch (keyData)
        {
            case Keys.Tab: SwitchPanel(); return true;
            case Keys.F1: ShowHelp(); return true;
            case Keys.F2: Rename(); return true;
            case Keys.F3: View(); return true;
            case Keys.F4: Edit(); return true;
            case Keys.Shift | Keys.F4: NewFile(); return true;
            case Keys.F5: CopyMove(false); return true;
            case Keys.F6: CopyMove(true); return true;
            case Keys.Shift | Keys.F6: Rename(); return true;
            case Keys.F7: MakeDir(); return true;
            case Keys.Control | Keys.Shift | Keys.N: MakeDir(); return true;
            case Keys.F8: Delete(false); return true;
            case Keys.Shift | Keys.F8: Delete(true); return true;
            case Keys.Alt | Keys.F7: Search(); return true;
            case Keys.Control | Keys.Shift | Keys.F: Search(); return true;
            case Keys.Shift | Keys.F2: CompareDirs(); return true;
            case Keys.Alt | Keys.F5: Pack(); return true;
            case Keys.Alt | Keys.F9: Unpack(); return true;
            case Keys.Alt | Keys.Enter: Properties(); return true;
            case Keys.Alt | Keys.Shift | Keys.Enter: Active.CalcAllSizes(); return true;
            case Keys.Alt | Keys.Left: Active.GoBack(); return true;
            case Keys.Alt | Keys.Right: Active.GoForward(); return true;
            case Keys.Alt | Keys.Up: Active.GoUp(); return true;
            case Keys.Control | Keys.M: MultiRename(); return true;
            case Keys.Control | Keys.U: Swap(); return true;
            case Keys.Control | Keys.T: Active.NewTab(); return true;
            case Keys.Control | Keys.W: Active.CloseTab(); return true;
            case Keys.Control | Keys.Tab: Active.NextTab(1); return true;
            case Keys.Control | Keys.Shift | Keys.Tab: Active.NextTab(-1); return true;
            case Keys.Control | Keys.R: RefreshBoth(); return true;
            case Keys.Control | Keys.H: ToggleHidden(); return true;
            case Keys.Control | Keys.D: ShowFavorites(); return true;
            case Keys.Control | Keys.Shift | Keys.D: ToggleTheme(); return true;
            case Keys.Control | Keys.Shift | Keys.S: TreeSize(); return true;
            case Keys.Control | Keys.F3: Active.SetSort(SortField.Name, true); return true;
            case Keys.Control | Keys.F4: Active.SetSort(SortField.Ext, true); return true;
            case Keys.Control | Keys.F5: Active.SetSort(SortField.Date, true); return true;
            case Keys.Control | Keys.F6: Active.SetSort(SortField.Size, true); return true;
            case Keys.Control | Keys.L: Active.FocusPath(); return true;
        }
        if (inList)
        {
            switch (keyData)
            {
                case Keys.Delete: Delete(false); return true;
                case Keys.Shift | Keys.Delete: Delete(true); return true;
                case Keys.Control | Keys.C: ClipboardSet(false); return true;
                case Keys.Control | Keys.X: ClipboardSet(true); return true;
                case Keys.Control | Keys.V: ClipboardPaste(); return true;
                case Keys.Control | Keys.Shift | Keys.C: CopyPaths(true); return true;
                case Keys.Control | Keys.Left: OpenInSide(left); return true;
                case Keys.Control | Keys.Right: OpenInSide(right); return true;
            }
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    // =====================================================================
    //  UI builders
    // =====================================================================
    static ToolStripMenuItem MI(string text, string keys, Action a, char glyph = '\0', IconTint tint = IconTint.Fore)
    {
        var mi = new ToolStripMenuItem(text) { ShortcutKeyDisplayString = keys };
        if (glyph != '\0') mi.Tag = new IconSpec(glyph, tint);
        mi.Click += (s, e) => a();
        return mi;
    }

    MenuStrip BuildMenu()
    {
        var ms = new MenuStrip { Padding = new Padding(4, 2, 0, 2) };

        var file = new ToolStripMenuItem("&File");
        file.DropDownItems.AddRange(new ToolStripItem[]
        {
            MI("Open", "Enter", () => Active.OpenFocused()),
            MI("Open with…", "", OpenWith, Glyph.OpenWith),
            MI("View", "F3", View, Glyph.View),
            MI("Edit", "F4", Edit, Glyph.Edit),
            new ToolStripSeparator(),
            MI("Copy…", "F5", () => CopyMove(false), Glyph.Copy, IconTint.Accent),
            MI("Move / Rename…", "F6", () => CopyMove(true), Glyph.Move, IconTint.Accent),
            MI("Rename…", "F2", Rename, Glyph.Rename),
            MI("New folder…", "F7", MakeDir, Glyph.NewFolder, IconTint.Amber),
            MI("New file…", "Shift+F4", NewFile, Glyph.NewFile),
            MI("Delete (Recycle Bin)", "F8 / Del", () => Delete(false), Glyph.Delete, IconTint.Red),
            MI("Delete permanently", "Shift+Del", () => Delete(true)),
            new ToolStripSeparator(),
            MI("Pack to ZIP…", "Alt+F5", Pack, Glyph.Zip),
            MI("Unpack ZIP…", "Alt+F9", Unpack, Glyph.Unzip),
            MI("Checksums (MD5/SHA)…", "", Checksum, Glyph.Checksum),
            new ToolStripSeparator(),
            MI("Properties", "Alt+Enter", Properties, Glyph.Info),
            new ToolStripSeparator(),
            MI("Exit", "Alt+F4", Close, Glyph.Exit)
        });

        var mark = new ToolStripMenuItem("&Mark");
        mark.DropDownItems.AddRange(new ToolStripItem[]
        {
            MI("Select all", "Ctrl+A", () => Active.SelectAll()),
            MI("Deselect all", "", () => Active.DeselectAll()),
            MI("Select group…", "Num +", () => Active.SelectGroup(true)),
            MI("Deselect group…", "Num -", () => Active.SelectGroup(false)),
            MI("Invert selection", "Num *", () => Active.InvertSelection()),
            MI("Select same extension", "", () => Active.SelectSameExt()),
            new ToolStripSeparator(),
            MI("Compare directories", "Shift+F2", CompareDirs, Glyph.CompareDirs),
            new ToolStripSeparator(),
            MI("Copy to clipboard", "Ctrl+C", () => ClipboardSet(false), Glyph.Copy),
            MI("Cut to clipboard", "Ctrl+X", () => ClipboardSet(true), Glyph.Cut),
            MI("Paste from clipboard", "Ctrl+V", ClipboardPaste, Glyph.Paste),
            MI("Copy full path(s)", "Ctrl+Shift+C", () => CopyPaths(true)),
            MI("Copy name(s)", "", () => CopyPaths(false))
        });

        var cmds = new ToolStripMenuItem("&Commands");
        cmds.DropDownItems.AddRange(new ToolStripItem[]
        {
            MI("Find files…", "Alt+F7", Search, Glyph.Find),
            MI("Multi-Rename tool…", "Ctrl+M", MultiRename, Glyph.Rename),
            MI("Compare files by content…", "", CompareFiles, Glyph.CompareFiles),
            MI("Synchronize directories…", "", Sync, Glyph.Sync),
            MI("Disk usage (TreeSize)…", "Ctrl+Shift+S", TreeSize, Glyph.Pie, IconTint.Accent),
            MI("Calculate folder sizes", "Alt+Shift+Enter", () => Active.CalcAllSizes()),
            MI("Quick filter", "Ctrl+F", () => Active.ShowFilter(), Glyph.Filter),
            new ToolStripSeparator(),
            MI("Swap panels", "Ctrl+U", Swap, Glyph.Swap),
            MI("Target = Source", "", () => Other.Navigate(Active.CurrentPath)),
            MI("Open folder in left panel", "Ctrl+Left", () => OpenInSide(left)),
            MI("Open folder in right panel", "Ctrl+Right", () => OpenInSide(right)),
            new ToolStripSeparator(),
            MI("Favorites / recent folders", "Ctrl+D", ShowFavorites, Glyph.Star, IconTint.Amber),
            new ToolStripSeparator(),
            MI("Open in Explorer", "", OpenExplorer, Glyph.Explorer),
            MI("Command prompt here", "", OpenCmd, Glyph.Terminal),
            MI("PowerShell here", "", OpenPowerShell, Glyph.Terminal),
            MI("Windows Terminal here", "", OpenTerminal, Glyph.Terminal)
        });

        var view = new ToolStripMenuItem("&View");
        miHidden = MI("Show hidden / system files", "Ctrl+H", ToggleHidden);
        miHidden.Checked = settings.ShowHidden;
        miDark = MI("Dark mode", "Ctrl+Shift+D", ToggleTheme);
        ToolStripMenuItem miHover = null;
        miHover = MI("Image preview on mouse hover", "", () =>
        {
            settings.HoverPreview = HoverPreviewer.Enabled = !HoverPreviewer.Enabled;
            miHover.Checked = settings.HoverPreview;
            if (!settings.HoverPreview) ImagePreview.Hide();
            settings.Save();
        });
        miHover.Checked = settings.HoverPreview;
        view.DropDownItems.AddRange(new ToolStripItem[]
        {
            miDark,
            miHidden,
            miHover,
            MI("Refresh", "Ctrl+R", RefreshBoth, Glyph.Refresh),
            new ToolStripSeparator(),
            MI("New tab", "Ctrl+T", () => Active.NewTab(), Glyph.Add),
            MI("Close tab", "Ctrl+W", () => Active.CloseTab(), Glyph.Close),
            MI("Next tab", "Ctrl+Tab", () => Active.NextTab(1)),
            new ToolStripSeparator(),
            MI("Sort by name", "Ctrl+F3", () => Active.SetSort(SortField.Name, true)),
            MI("Sort by extension", "Ctrl+F4", () => Active.SetSort(SortField.Ext, true)),
            MI("Sort by date", "Ctrl+F5", () => Active.SetSort(SortField.Date, true)),
            MI("Sort by size", "Ctrl+F6", () => Active.SetSort(SortField.Size, true))
        });

        var opts = new ToolStripMenuItem("&Options");
        opts.DropDownItems.AddRange(new ToolStripItem[]
        {
            MI("External editor (F4)…", "", SetEditor, Glyph.Edit),
            MI("Open settings folder", "", () => Process.Start(new ProcessStartInfo("explorer.exe", Util.Quote(Path.GetDirectoryName(AppSettings.FilePath)!)) { UseShellExecute = true }), Glyph.Settings)
        });

        var help = new ToolStripMenuItem("&Help");
        help.DropDownItems.AddRange(new ToolStripItem[]
        {
            MI("Keyboard shortcuts", "F1", ShowHelp, Glyph.Keyboard),
            MI("About File Commander", "", ShowAbout, Glyph.Info)
        });

        ms.Items.AddRange(new ToolStripItem[] { file, mark, cmds, view, opts, help });
        return ms;
    }

    ToolStrip BuildToolbar()
    {
        var ts = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, Padding = new Padding(6, 3, 6, 3) };
        ToolStripButton B(string text, string tip, Action a, char glyph, IconTint tint = IconTint.Fore, bool iconOnly = false)
        {
            var b = new ToolStripButton(text)
            {
                ToolTipText = tip,
                DisplayStyle = iconOnly ? ToolStripItemDisplayStyle.Image : ToolStripItemDisplayStyle.ImageAndText,
                TextImageRelation = TextImageRelation.ImageBeforeText,
                Tag = new IconSpec(glyph, tint),
                Padding = new Padding(3, 2, 3, 2)
            };
            b.Click += (s, e) => { a(); if (!IsDisposed) Active.FocusList(); };
            ts.Items.Add(b);
            return b;
        }
        void Sep() => ts.Items.Add(new ToolStripSeparator());

        B("Refresh", "Refresh (Ctrl+R)", RefreshBoth, Glyph.Refresh, iconOnly: true);
        B("Back", "Back (Alt+Left)", () => Active.GoBack(), Glyph.Back, iconOnly: true);
        B("Forward", "Forward (Alt+Right)", () => Active.GoForward(), Glyph.Forward, iconOnly: true);
        B("Up", "Parent folder (Backspace)", () => Active.GoUp(), Glyph.Up, iconOnly: true);
        B("New tab", "New tab (Ctrl+T)", () => Active.NewTab(), Glyph.Add, iconOnly: true);
        Sep();
        B("View", "View file (F3)", View, Glyph.View);
        B("Edit", "Edit file (F4)", Edit, Glyph.Edit);
        B("Copy", "Copy to other panel (F5)", () => CopyMove(false), Glyph.Copy, IconTint.Accent);
        B("Move", "Move to other panel (F6)", () => CopyMove(true), Glyph.Move, IconTint.Accent);
        B("Folder", "Create folder (F7)", MakeDir, Glyph.NewFolder, IconTint.Amber);
        B("Delete", "Delete to Recycle Bin (F8 / Del)", () => Delete(false), Glyph.Delete, IconTint.Red);
        Sep();
        B("Find", "Find files (Alt+F7)", Search, Glyph.Find);
        B("Rename", "Multi-Rename tool (Ctrl+M)", MultiRename, Glyph.Rename);
        B("Compare", "Compare directories – mark differences (Shift+F2)", CompareDirs, Glyph.CompareDirs);
        B("Sync", "Synchronize directories", Sync, Glyph.Sync, IconTint.Green);
        B("Diff", "Compare two files by content", CompareFiles, Glyph.CompareFiles);
        B("TreeSize", "Disk usage – which folders use the most space (Ctrl+Shift+S)", TreeSize, Glyph.Pie, IconTint.Accent);
        Sep();
        B("Zip", "Pack selected files to ZIP (Alt+F5)", Pack, Glyph.Zip);
        B("Unzip", "Unpack ZIP archive (Alt+F9)", Unpack, Glyph.Unzip);
        B("Checksum", "MD5 / SHA checksums", Checksum, Glyph.Checksum, iconOnly: true);
        Sep();
        tbHidden = B("Hidden", "Show hidden / system files (Ctrl+H)", ToggleHidden, Glyph.Hidden, iconOnly: true);
        tbHidden.Checked = settings.ShowHidden;
        B("Swap", "Swap panels (Ctrl+U)", Swap, Glyph.Swap, iconOnly: true);
        B("Terminal", "Open command prompt here", OpenCmd, Glyph.Terminal, iconOnly: true);
        B("Explorer", "Open current folder in Explorer", OpenExplorer, Glyph.Explorer, iconOnly: true);

        var about = B("About", "Version and author", ShowAbout, Glyph.Info);
        about.Alignment = ToolStripItemAlignment.Right;
        tbTheme = B("Dark", "Switch to dark mode (Ctrl+Shift+D)", ToggleTheme, Glyph.Moon, IconTint.Amber);
        tbTheme.Alignment = ToolStripItemAlignment.Right;
        return ts;
    }

    ContextMenuStrip BuildContextMenu()
    {
        var c = new ContextMenuStrip();
        c.Items.AddRange(new ToolStripItem[]
        {
            MI("Open", "Enter", () => Active.OpenFocused()),
            MI("Open with…", "", OpenWith, Glyph.OpenWith),
            MI("View", "F3", View, Glyph.View),
            MI("Edit", "F4", Edit, Glyph.Edit),
            new ToolStripSeparator(),
            MI("Cut", "Ctrl+X", () => ClipboardSet(true), Glyph.Cut),
            MI("Copy", "Ctrl+C", () => ClipboardSet(false), Glyph.Copy),
            MI("Paste", "Ctrl+V", ClipboardPaste, Glyph.Paste),
            MI("Copy full path", "Ctrl+Shift+C", () => CopyPaths(true)),
            MI("Copy name", "", () => CopyPaths(false)),
            new ToolStripSeparator(),
            MI("Copy to other panel…", "F5", () => CopyMove(false), Glyph.Copy, IconTint.Accent),
            MI("Move to other panel…", "F6", () => CopyMove(true), Glyph.Move, IconTint.Accent),
            MI("Rename…", "F2", Rename, Glyph.Rename),
            MI("Delete", "Del", () => Delete(false), Glyph.Delete, IconTint.Red),
            new ToolStripSeparator(),
            MI("New folder…", "F7", MakeDir, Glyph.NewFolder, IconTint.Amber),
            MI("New file…", "Shift+F4", NewFile, Glyph.NewFile),
            new ToolStripSeparator(),
            MI("Pack to ZIP…", "Alt+F5", Pack, Glyph.Zip),
            MI("Unpack ZIP…", "Alt+F9", Unpack, Glyph.Unzip),
            MI("Checksums…", "", Checksum, Glyph.Checksum),
            MI("Calculate folder size", "Space", () => { var f = Active.FocusedItem; if (f is { IsDir: true }) Active.CalcSize(f); }),
            MI("Analyze disk usage (TreeSize)…", "Ctrl+Shift+S", TreeSize, Glyph.Pie, IconTint.Accent),
            new ToolStripSeparator(),
            MI("Show in Explorer", "", OpenExplorer, Glyph.Explorer),
            MI("Command prompt here", "", OpenCmd, Glyph.Terminal),
            new ToolStripSeparator(),
            MI("Properties", "Alt+Enter", Properties, Glyph.Info)
        });
        return c;
    }

    // =====================================================================
    //  File commands
    // =====================================================================
    void View()
    {
        var f = Active.FocusedItem;
        if (f == null) return;
        if (f.IsDir)
        {
            if (!f.IsParent) Active.CalcSize(f);
            return;
        }
        var siblings = Active.Items.Where(x => !x.IsDir).Select(x => x.FullPath).ToList();
        new ViewerForm(f.FullPath, siblings).Show();
    }

    void Edit()
    {
        var f = Active.FocusedItem;
        if (f == null || f.IsDir) return;
        OpenInEditor(f.FullPath);
    }

    void OpenInEditor(string p)
    {
        try
        {
            Process.Start(new ProcessStartInfo(settings.Editor, "\"" + p + "\"")
            {
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(p)
            });
        }
        catch (Exception ex) { Err($"Cannot start editor '{settings.Editor}':\n{ex.Message}"); }
    }

    void OpenWith()
    {
        var f = Active.FocusedItem;
        if (f == null || f.IsDir) return;
        Native.ShellVerb(Handle, f.FullPath, "openas");
    }

    void Properties()
    {
        var f = Active.FocusedItem;
        string p = f == null || f.IsParent ? Active.CurrentPath : f.FullPath;
        Native.ShellVerb(Handle, p, "properties");
    }

    void NewFile()
    {
        var name = InputDialog.Show(this, "New file", "File name:", "New Text Document.txt", true);
        if (string.IsNullOrWhiteSpace(name)) return;
        var p = Path.Combine(Active.CurrentPath, name.Trim());
        try
        {
            if (!File.Exists(p)) File.WriteAllBytes(p, Array.Empty<byte>());
            Active.RefreshList(Path.GetFileName(p));
            OpenInEditor(p);
        }
        catch (Exception ex) { Err(ex.Message); }
    }

    void MakeDir()
    {
        var name = InputDialog.Show(this, "New folder", @"Folder name (use \ to create nested folders):", "New Folder");
        if (string.IsNullOrWhiteSpace(name)) return;
        try
        {
            name = name.Trim();
            Directory.CreateDirectory(Path.Combine(Active.CurrentPath, name));
            Active.RefreshList(name.Split('\\', '/')[0]);
        }
        catch (Exception ex) { Err(ex.Message); }
    }

    void Rename()
    {
        var sel = Active.GetSelected();
        if (sel.Count == 0) return;
        if (sel.Count > 1) { MultiRename(); return; }
        var it = sel[0];
        var nn = InputDialog.Show(this, "Rename", $"Rename \"{it.Name}\" to:", it.Name, !it.IsDir);
        if (string.IsNullOrWhiteSpace(nn) || nn == it.Name) return;
        nn = nn.Trim();
        string dest = Path.Combine(Path.GetDirectoryName(it.FullPath)!, nn);
        try
        {
            if (it.IsDir)
            {
                if (Util.SamePath(it.FullPath, dest))
                {
                    string tmp = it.FullPath + ".~fc" + Guid.NewGuid().ToString("N")[..8];
                    Directory.Move(it.FullPath, tmp);
                    Directory.Move(tmp, dest);
                }
                else Directory.Move(it.FullPath, dest);
            }
            else File.Move(it.FullPath, dest);
            Active.RefreshList(Path.GetFileName(dest));
        }
        catch (Exception ex) { Err(ex.Message); }
    }

    void CopyMove(bool move)
    {
        var sel = Active.GetSelected();
        if (sel.Count == 0) return;
        string verb = move ? "Move" : "Copy";
        string input = InputDialog.Show(this, move ? "Move / Rename" : "Copy",
            $"{verb} {Describe(sel)} to:", Util.WithSep(Other.CurrentPath));
        if (input == null) return;
        input = Environment.ExpandEnvironmentVariables(input.Trim().Trim('"'));
        if (input == "") return;

        string full;
        try
        {
            full = Path.IsPathRooted(input) ? input : Path.Combine(Active.CurrentPath, input);
            bool endsSep = full.EndsWith('\\') || full.EndsWith('/');
            full = Path.GetFullPath(full);
            string targetDir, newName = null;
            if (endsSep || Directory.Exists(full)) targetDir = full;
            else if (sel.Count == 1) { targetDir = Path.GetDirectoryName(full); newName = Path.GetFileName(full); }
            else targetDir = full;
            FileOperation.Start(this, move ? OpKind.Move : OpKind.Copy, sel.Select(x => x.FullPath).ToList(),
                targetDir, newName, RefreshBoth);
        }
        catch (Exception ex) { Err(ex.Message); }
    }

    void Delete(bool permanent)
    {
        var sel = Active.GetSelected();
        if (sel.Count == 0) return;
        var paths = sel.Select(x => x.FullPath).ToList();
        bool recycle = !permanent && Util.SupportsRecycleBin(paths[0]);
        string msg = recycle
            ? $"Move {Describe(sel)} to the Recycle Bin?"
            : (permanent ? "" : "This location has no Recycle Bin.\n\n") + $"PERMANENTLY delete {Describe(sel)}?\nThis cannot be undone.";
        if (MessageBox.Show(this, msg, "Delete", MessageBoxButtons.YesNo,
                recycle ? MessageBoxIcon.Question : MessageBoxIcon.Warning,
                recycle ? MessageBoxDefaultButton.Button1 : MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        if (recycle)
        {
            Native.RecycleFiles(paths, Handle);
            RefreshBoth();
        }
        else FileOperation.Start(this, OpKind.Delete, paths, null, null, RefreshBoth);
    }

    void Pack()
    {
        var sel = Active.GetSelected();
        if (sel.Count == 0) return;
        string name = sel.Count == 1 ? sel[0].BaseName : Util.TabTitle(Active.CurrentPath).Trim('\\', ':');
        if (string.IsNullOrWhiteSpace(name)) name = "archive";
        var dest = InputDialog.Show(this, "Pack to ZIP", $"Pack {Describe(sel)} into:", Path.Combine(Other.CurrentPath, name + ".zip"), true);
        if (string.IsNullOrWhiteSpace(dest)) return;
        dest = Path.GetFullPath(Path.Combine(Active.CurrentPath, dest.Trim().Trim('"')));
        if (File.Exists(dest) && MessageBox.Show(this, $"{dest}\nalready exists. Overwrite?", "Pack",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        FileOperation.Start(this, OpKind.Pack, sel.Select(x => x.FullPath).ToList(), dest, null, RefreshBoth);
    }

    void Unpack()
    {
        var sel = Active.GetSelected().Where(x => !x.IsDir).ToList();
        var zips = sel.Where(x => x.Ext.Equals("zip", StringComparison.OrdinalIgnoreCase)).ToList();
        if (zips.Count == 0 && sel.Count == 1) zips = sel; // try any single file (jar, nupkg, docx …)
        if (zips.Count == 0) { Err("Select one or more ZIP archives."); return; }
        string def = zips.Count == 1 ? Path.Combine(Other.CurrentPath, zips[0].BaseName) : Other.CurrentPath;
        var dest = InputDialog.Show(this, "Unpack", $"Unpack {Describe(zips)} to folder:", def);
        if (string.IsNullOrWhiteSpace(dest)) return;
        dest = Path.GetFullPath(Path.Combine(Active.CurrentPath, dest.Trim().Trim('"')));
        FileOperation.Start(this, OpKind.Unpack, zips.Select(x => x.FullPath).ToList(), dest, null, RefreshBoth);
    }

    void Checksum()
    {
        var sel = Active.GetSelected();
        if (sel.Count == 0) return;
        new ChecksumForm(sel.Select(x => x.FullPath).ToList()).Show(this);
    }

    // =====================================================================
    //  Clipboard
    // =====================================================================
    void ClipboardSet(bool cut)
    {
        var sel = Active.GetSelected();
        if (sel.Count == 0) return;
        var sc = new StringCollection();
        sc.AddRange(sel.Select(x => x.FullPath).ToArray());
        var d = new DataObject();
        d.SetFileDropList(sc);
        d.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(cut ? 2 : 5)));
        Clipboard.SetDataObject(d, true);
    }

    void ClipboardPaste()
    {
        if (!Clipboard.ContainsFileDropList()) return;
        var files = Clipboard.GetFileDropList().Cast<string>().ToList();
        bool move = false;
        if (Clipboard.GetData("Preferred DropEffect") is MemoryStream ms)
        {
            var b = new byte[4];
            if (ms.Read(b, 0, 4) == 4) move = (BitConverter.ToInt32(b, 0) & 2) != 0;
        }
        FileOperation.Start(this, move ? OpKind.Move : OpKind.Copy, files, Active.CurrentPath, null, () =>
        {
            RefreshBoth();
            if (move) Clipboard.Clear();
        });
    }

    void CopyPaths(bool full)
    {
        var sel = Active.GetSelected();
        string text = sel.Count == 0
            ? Active.CurrentPath
            : string.Join(Environment.NewLine, sel.Select(x => full ? x.FullPath : x.Name));
        Clipboard.SetText(text);
    }

    // =====================================================================
    //  Tools
    // =====================================================================
    void CompareDirs()
    {
        var L = left.AllItems.Where(x => !x.IsDir).ToDictionary(x => x.Name, StringComparer.OrdinalIgnoreCase);
        var R = right.AllItems.Where(x => !x.IsDir).ToDictionary(x => x.Name, StringComparer.OrdinalIgnoreCase);
        var ml = new Dictionary<string, CompareMark>(StringComparer.OrdinalIgnoreCase);
        var mr = new Dictionary<string, CompareMark>(StringComparer.OrdinalIgnoreCase);
        int uL = 0, uR = 0, nL = 0, nR = 0, diff = 0, eq = 0;
        foreach (var (name, l) in L)
        {
            if (!R.TryGetValue(name, out var r)) { ml[name] = CompareMark.Unique; uL++; continue; }
            double dt = (l.Modified - r.Modified).TotalSeconds;
            if (dt > 2) { ml[name] = CompareMark.Newer; mr[name] = CompareMark.Older; nL++; }
            else if (dt < -2) { ml[name] = CompareMark.Older; mr[name] = CompareMark.Newer; nR++; }
            else if (l.Size != r.Size) { ml[name] = mr[name] = CompareMark.Different; diff++; }
            else { ml[name] = mr[name] = CompareMark.Equal; eq++; }
        }
        foreach (var name in R.Keys)
            if (!L.ContainsKey(name)) { mr[name] = CompareMark.Unique; uR++; }
        left.SetMarks(ml);
        right.SetMarks(mr);
        MessageBox.Show(this,
            $"Left panel:   {nL} newer,  {uL} only here\n" +
            $"Right panel:  {nR} newer,  {uR} only here\n" +
            $"Same date but different size:  {diff}\n" +
            $"Identical:  {eq}\n\n" +
            "Newer and unique files are now selected in both panels — press F5 to copy them across.\n\n" +
            "Colors:  red = newer,  green = only here,  orange = size differs,  gray = older",
            "Compare directories", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    void CompareFiles()
    {
        string a = null, b = null;
        var sel = Active.GetSelected().Where(x => !x.IsDir).ToList();
        if (sel.Count >= 2) { a = sel[0].FullPath; b = sel[1].FullPath; }
        else if (sel.Count == 1)
        {
            a = sel[0].FullPath;
            var same = Other.AllItems.FirstOrDefault(x => !x.IsDir && x.Name.Equals(sel[0].Name, StringComparison.OrdinalIgnoreCase));
            var otherSel = Other.GetSelected().FirstOrDefault(x => !x.IsDir);
            b = same?.FullPath ?? otherSel?.FullPath;
            if (Active == right) (a, b) = (b, a);
        }
        new FileCompareForm(a, b).Show(this);
    }

    void Sync() => new SyncForm(left.CurrentPath, right.CurrentPath, RefreshBoth).Show(this);

    void TreeSize()
    {
        var f = Active.FocusedItem;
        string path = f is { IsDir: true, IsParent: false } && Active.GetSelected().Count <= 1 ? f.FullPath : Active.CurrentPath;
        var target = Active;
        new TreeSizeForm(path, (dir, name) =>
        {
            target.Navigate(dir, true, name);
            Activate();
            SetActive(target);
            target.FocusList();
        }).Show(this);
    }

    void Search()
    {
        var target = Active;
        new SearchForm(Active.CurrentPath, (dir, name) =>
        {
            target.Navigate(dir, true, name);
            Activate();
            SetActive(target);
            target.FocusList();
        }).Show(this);
    }

    void MultiRename()
    {
        var sel = Active.GetSelected();
        if (sel.Count == 0) return;
        using var f = new MultiRenameForm(sel.Select(x => x.FullPath).ToList());
        f.ShowDialog(this);
        Active.RefreshList();
    }

    void Swap()
    {
        string a = left.CurrentPath, b = right.CurrentPath;
        left.Navigate(b);
        right.Navigate(a);
    }

    void OpenInSide(FilePanel target)
    {
        var src = target == left ? right : left;
        var f = src.FocusedItem;
        string p = f != null && f.IsDir && !f.IsParent && src == Active ? f.FullPath : src.CurrentPath;
        target.Navigate(p);
    }

    void ToggleHidden()
    {
        settings.ShowHidden = FilePanel.ShowHidden = !FilePanel.ShowHidden;
        miHidden.Checked = tbHidden.Checked = settings.ShowHidden;
        RefreshBoth();
    }

    void SetEditor()
    {
        var e = InputDialog.Show(this, "External editor", "Program used by F4 (e.g. notepad.exe, code, notepad++.exe):", settings.Editor);
        if (string.IsNullOrWhiteSpace(e)) return;
        settings.Editor = e.Trim();
        settings.Save();
    }

    void ShowFavorites()
    {
        var m = new ContextMenuStrip();
        foreach (var fav in settings.Favorites)
        {
            var p = fav;
            m.Items.Add("★  " + p, null, (s, e) => Active.Navigate(p));
        }
        if (settings.Favorites.Count > 0) m.Items.Add(new ToolStripSeparator());

        void Special(string label, string path)
        {
            if (!string.IsNullOrEmpty(path) && Directory.Exists(path))
                m.Items.Add($"{label}   ({path})", null, (s, e) => Active.Navigate(path));
        }
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Special("Desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        Special("Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        Special("Downloads", Path.Combine(home, "Downloads"));
        Special("User folder", home);
        Special("OneDrive", Environment.GetEnvironmentVariable("OneDrive"));
        Special("AppData", Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
        Special("Temp", Path.GetTempPath().TrimEnd('\\'));

        var recent = new ToolStripMenuItem("Recent folders");
        foreach (var r in left.RecentDirs.Concat(right.RecentDirs).Distinct(StringComparer.OrdinalIgnoreCase).Take(20))
        {
            var p = r;
            recent.DropDownItems.Add(p, null, (s, e) => Active.Navigate(p));
        }
        if (recent.DropDownItems.Count > 0)
        {
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(recent);
        }

        m.Items.Add(new ToolStripSeparator());
        string cur = Active.CurrentPath;
        if (!settings.Favorites.Any(f => Util.SamePath(f, cur)))
            m.Items.Add("Add current folder to favorites", null, (s, e) => { settings.Favorites.Add(cur); settings.Save(); });
        else
            m.Items.Add("Remove current folder from favorites", null, (s, e) =>
            {
                settings.Favorites.RemoveAll(f => Util.SamePath(f, cur));
                settings.Save();
            });
        m.Closed += (s, e) => BeginInvoke(new Action(m.Dispose));
        m.Show(Active.MenuAnchor);
    }

    void OpenExplorer()
    {
        var f = Active.FocusedItem;
        try
        {
            if (f != null && !f.IsParent) Process.Start("explorer.exe", $"/select,\"{f.FullPath}\"");
            else Process.Start("explorer.exe", $"\"{Active.CurrentPath}\"");
        }
        catch (Exception ex) { Err(ex.Message); }
    }

    void StartIn(string exe, string args = "")
    {
        Process.Start(new ProcessStartInfo(exe, args) { WorkingDirectory = Active.CurrentPath, UseShellExecute = true });
    }

    void OpenCmd()
    {
        try { StartIn("cmd.exe"); } catch (Exception ex) { Err(ex.Message); }
    }

    void OpenPowerShell()
    {
        try { StartIn("pwsh.exe"); }
        catch
        {
            try { StartIn("powershell.exe"); } catch (Exception ex) { Err(ex.Message); }
        }
    }

    void OpenTerminal()
    {
        try { StartIn("wt.exe", $"-d \"{Active.CurrentPath}\""); }
        catch { OpenPowerShell(); }
    }

    // =====================================================================
    //  Command line
    // =====================================================================
    void CmdBox_KeyDown(object sender, KeyEventArgs e)
    {
        switch (e.KeyCode)
        {
            case Keys.Enter:
                e.SuppressKeyPress = true;
                RunCommand(cmdBox.Text);
                break;
            case Keys.Escape:
                e.SuppressKeyPress = true;
                cmdBox.Clear();
                Active.FocusList();
                break;
            case Keys.Up when cmdHistory.Count > 0:
                e.SuppressKeyPress = true;
                cmdHistIndex = Math.Max(0, cmdHistIndex - 1);
                cmdBox.Text = cmdHistory[cmdHistIndex];
                cmdBox.SelectionStart = cmdBox.Text.Length;
                break;
            case Keys.Down when cmdHistory.Count > 0:
                e.SuppressKeyPress = true;
                if (cmdHistIndex < cmdHistory.Count - 1)
                {
                    cmdHistIndex++;
                    cmdBox.Text = cmdHistory[cmdHistIndex];
                    cmdBox.SelectionStart = cmdBox.Text.Length;
                }
                else { cmdHistIndex = cmdHistory.Count; cmdBox.Clear(); }
                break;
        }
    }

    void RunCommand(string cmd)
    {
        cmd = cmd.Trim();
        if (cmd == "") return;
        cmdHistory.Remove(cmd);
        cmdHistory.Add(cmd);
        cmdHistIndex = cmdHistory.Count;
        cmdBox.Clear();

        if (cmd.Equals("cd..", StringComparison.OrdinalIgnoreCase)) { Active.GoUp(); return; }
        if (cmd.StartsWith("cd ", StringComparison.OrdinalIgnoreCase) || cmd.StartsWith("cd\\", StringComparison.OrdinalIgnoreCase))
        {
            string arg = cmd[2..].Trim().Trim('"');
            Active.Navigate(Path.Combine(Active.CurrentPath, arg));
            Active.FocusList();
            return;
        }
        if (cmd.Length == 2 && cmd[1] == ':') { Active.Navigate(cmd + "\\"); Active.FocusList(); return; }

        try { StartIn("cmd.exe", "/k " + cmd); }
        catch (Exception ex) { Err(ex.Message); }
    }

    // =====================================================================
    void ShowHelp()
    {
        const string text = """
            FILE COMMANDER – KEYBOARD SHORTCUTS
            ===================================

            Navigation
              Tab                 Switch between left / right panel
              Enter               Open folder / run file
              Backspace           Parent folder
              Alt+Left / Right    History back / forward  (also mouse back/forward buttons)
              Ctrl+Left / Right   Show folder under cursor (or current folder) in left / right panel
              Ctrl+U              Swap panels
              Ctrl+D              Favorites, special folders, recent folders
              Ctrl+T / Ctrl+W     New tab / close tab   (middle-click a tab to close it)
              Ctrl+Tab            Next tab
              Type letters        Jump to file starting with these letters
              Ctrl+F              Quick filter (wildcards allowed, Esc closes)

            Selection
              Insert              Toggle selection and move down
              Space               Toggle selection (on folders: calculate size)
              Shift/Ctrl+Click    Standard multi selection
              Ctrl+A              Select all
              Num +  /  Num -     Select / deselect group by mask (*.txt;*.log, !*.bak)
              Num *               Invert selection

            File operations
              F2 / Shift+F6       Rename (multiple selected → Multi-Rename tool)
              F3                  Viewer (text / hex / image; N/P = next/prev file)
              F4                  Edit in external editor   Shift+F4  New file
              F5                  Copy to other panel       F6        Move / rename
              F7                  New folder (nested: a\b\c)
              F8 / Del            Delete to Recycle Bin     Shift+Del Delete permanently
              Ctrl+C / X / V      Clipboard copy / cut / paste (works with Explorer)
              Ctrl+Shift+C        Copy full path(s) as text
              Alt+Enter           Properties
              Alt+F5 / Alt+F9     Pack to ZIP / unpack ZIP
              Drag & drop         Copy (hold Shift to move), also to/from Explorer

            Tools
              Alt+F7              Find files (name masks + text content)
              Ctrl+M              Multi-Rename tool ([N] [E] [C] [P] [YMD] masks, regex)
              Shift+F2            Compare directories (marks newer / unique files)
              Ctrl+Shift+S        Disk usage analyzer (TreeSize): folder tree by size, treemap,
                                  largest files, file types; Del = delete to Recycle Bin
              Commands menu       Synchronize directories, compare files by content,
                                  checksums, folder sizes, terminal / Explorer here
              Ctrl+H              Show / hide hidden files
              Ctrl+R              Refresh
              Ctrl+F3..F6         Sort by name / ext / date / size

            Command line (bottom)
              Runs commands in the current folder (cmd /k). "cd <dir>" and "d:" navigate.
              Ctrl+Enter in a panel inserts the file name into the command line.
            """;
        using var f = new TextForm("Keyboard shortcuts", text, new Size(760, 680));
        f.ShowDialog(this);
    }
}
