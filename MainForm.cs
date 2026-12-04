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
    ToolStripMenuItem miHidden, miTiles;
    ToolStripButton tbHidden;

    FilePanel Active => active ?? left;
    FilePanel Other => Active == left ? right : left;

    public MainForm(string[] args)
    {
        startArgs = args ?? Array.Empty<string>();
        settings = AppSettings.Load();
        FilePanel.ShowHidden = settings.ShowHidden;
        FilePanel.TileMode = settings.PanelTiles;
        left.ApplyView();
        right.ApplyView();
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
        var fkeys = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = ThemeManager.Scale(34), ColumnCount = 8, RowCount = 1, Margin = Padding.Empty, Padding = new Padding(2, 1, 2, 3) };
        (string text, IconSpec icon, Action action)[] fk =
        {
            (Tr("F2  Rename"), new IconSpec(Glyph.Rename), () => Rename()),
            (Tr("F3  View"), new IconSpec(Glyph.View), () => View()),
            (Tr("F4  Edit"), new IconSpec(Glyph.Edit), () => Edit()),
            (Tr("F5  Copy"), new IconSpec(Glyph.Copy, IconTint.Accent), () => CopyMove(false)),
            (Tr("F6  Move"), new IconSpec(Glyph.Move, IconTint.Accent), () => CopyMove(true)),
            (Tr("F7  New Folder"), new IconSpec(Glyph.NewFolder, IconTint.Amber), () => MakeDir()),
            (Tr("F8  Delete"), new IconSpec(Glyph.Delete, IconTint.Red), () => Delete(false)),
            (Tr("Alt+F4  Exit"), new IconSpec(Glyph.Exit), () => Close())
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
            {
                if (p.Remote == null)
                {
                    FileOperation.Start(this, move ? OpKind.Move : OpKind.Copy, files.ToList(), target, null, RefreshBoth);
                    return;
                }
                // dropped onto a remote panel: upload instead of treating the remote path as a local folder
                if (move) { Err(Tr("Moving between a remote panel and a local folder is not supported yet. Use F5 to copy.")); return; }
                var prof = p.Remote;
                var list = files.ToList();
                RemoteUpload(prof, list, target, p);
            };
            p.RemoteDownloadRequested += (prof, items, dir) =>
                RemoteDownload(prof, items, dir);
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
            tbTheme.Text = t.Dark ? Tr("Light") : Tr("Dark");
            tbTheme.ToolTipText = t.Dark ? Tr("Switch to light mode") : "Switch to dark mode";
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

    /// <summary>Ctrl+Shift+P: search the menu commands by name and run the chosen one.</summary>
    void ShowCommandSearch()
    {
        var commands = new List<(string Text, string Keys, ToolStripMenuItem Item)>();
        void Collect(ToolStripItemCollection items)
        {
            foreach (ToolStripItem it in items)
            {
                if (it is not ToolStripMenuItem mi) continue;
                if (mi.HasDropDownItems) Collect(mi.DropDownItems);
                else if (mi.Enabled && mi.Available)
                    commands.Add((mi.Text.Replace("&", "").TrimEnd('.', '…', ' '), mi.ShortcutKeyDisplayString ?? "", mi));
            }
        }
        Collect(MainMenuStrip.Items);

        using var f = new CommandSearchForm(commands);
        if (f.ShowDialog(this) == DialogResult.OK && f.Chosen != null)
            f.Chosen.PerformClick();
    }

    // =====================================================================
    //  Remote panel (SFTP / SCP)
    // =====================================================================

    /// <summary>Commands → Remote connection: after a successful test the server opens in the other panel.</summary>
    void ShowRemote()
    {
        using var f = new RemoteForm(settings);
        if (f.ShowDialog(this) != DialogResult.OK || f.Result == null) return;
        var target = Other;
        target.EnterRemote(f.Result, f.Result.RemotePath);
    }

    void Disconnect()
    {
        var r = left.Remote != null ? left : right.Remote != null ? right : null;
        if (r == null) { Err(Tr("No remote connection is open.")); return; }
        r.LeaveRemote();
    }

    /// <summary>Blocks local-only operations while a panel shows a remote server.</summary>
    bool RemoteBlocked(string feature)
    {
        if (left.Remote == null && right.Remote == null) return false;
        Err(Fmt("{0} is not available while a remote panel is open.", Tr(feature)));
        return true;
    }

    bool remoteBusy;

    /// <summary>Runs one remote transfer or folder action in the background. The window title shows the progress.</summary>
    async void RemoteRun(string text, Func<CancellationToken, Task> work, Action done)
    {
        if (remoteBusy) { Err(Tr("A remote operation is already running.")); return; }
        remoteBusy = true;
        string title = Text;
        Text = title + "  –  " + text;
        Cursor = Cursors.WaitCursor;
        try { await work(CancellationToken.None); }
        catch (Exception ex) { Err(ex.Message); }
        finally
        {
            remoteBusy = false;
            Text = title;
            Cursor = Cursors.Default;
            done?.Invoke();
        }
    }

    /// <summary>
    /// Asks before an existing item is replaced, like local copies. mode: 0 ask, 1 overwrite all, 2 skip all.
    /// Returns true to overwrite, false to skip, null to cancel the whole transfer.
    /// </summary>
    bool? AskOverwrite(string name, ref int mode)
    {
        if (mode == 1) return true;
        if (mode == 2) return false;
        int r = ChoiceDialog.Show(this, Tr("Overwrite?"), Fmt("The target file already exists:\n{0}", name),
            Tr("Overwrite"), Tr("Overwrite all"), Tr("Skip"), Tr("Skip all"), Tr("Cancel"));
        switch (r)
        {
            case 0: return true;
            case 1: mode = 1; return true;
            case 2: return false;
            case 3: mode = 2; return false;
            default: return null;
        }
    }

    /// <summary>Uploads local items into a remote folder; asks before replacing remote items.</summary>
    void RemoteUpload(RemoteProfile prof, List<string> locals, string remoteDir, FilePanel panel)
    {
        RemoteRun(Tr("Uploading…"), async ct =>
        {
            var existing = (await RemoteClient.ListAsync(prof, remoteDir, ct)).Select(e => e.Name).ToHashSet(StringComparer.Ordinal);
            var todo = new List<string>();
            int mode = 0;
            foreach (var lp in locals)
            {
                string name = Path.GetFileName(lp);
                if (existing.Contains(name))
                {
                    bool? ok = AskOverwrite(RemoteClient.RemoteJoin(remoteDir, name), ref mode);
                    if (ok == null) return;          // cancelled
                    if (ok == false) continue;       // skipped
                }
                todo.Add(lp);
            }
            if (todo.Count > 0) await RemoteClient.UploadAsync(prof, todo, remoteDir, ct);
        }, () => panel.RefreshList());
    }

    /// <summary>Downloads remote items into a local folder; asks before replacing local items.</summary>
    void RemoteDownload(RemoteProfile prof, List<(string Remote, bool IsDir, string Name)> items, string localDir)
    {
        RemoteRun(Tr("Downloading…"), async ct =>
        {
            var todo = new List<(string Remote, bool IsDir, string Name)>();
            int mode = 0;
            foreach (var it in items)
            {
                string dst = Path.Combine(localDir, it.Name);
                if (File.Exists(dst) || Directory.Exists(dst))
                {
                    bool? ok = AskOverwrite(dst, ref mode);
                    if (ok == null) return;
                    if (ok == false) continue;
                }
                todo.Add(it);
            }
            if (todo.Count > 0) await RemoteClient.DownloadAsync(prof, todo, localDir, ct);
        }, RefreshBoth);
    }

    /// <summary>F5 between a local and a remote panel: download from remote, or upload the local selection.</summary>
    void RemoteCopy(bool move)
    {
        if (move) { Err(Tr("Moving between a remote panel and a local folder is not supported yet. Use F5 to copy.")); return; }
        if (left.Remote != null && right.Remote != null) { Err(Tr("Copying between two remote folders is not supported yet.")); return; }
        var sel = Active.GetSelected();
        if (sel.Count == 0) return;
        if (Active.Remote != null)
        {
            var prof = Active.Remote;
            var chosen = sel.Select(x => (Remote: x.FullPath, IsDir: x.IsDir, Name: x.Name)).ToList();
            string localDir = Other.CurrentPath;
            RemoteDownload(prof, chosen, localDir);
        }
        else
        {
            var prof = Other.Remote;
            var target = Other;   // fixed before the upload: the active panel may change while it runs
            var locals = sel.Select(x => x.FullPath).ToList();
            string remoteDir = Other.CurrentPath;
            RemoteUpload(prof, locals, remoteDir, target);
        }
    }

    void RemoteMakeDir()
    {
        var name = InputDialog.Show(this, Tr("New folder"), Tr("Folder name:"), "New Folder");
        if (string.IsNullOrWhiteSpace(name)) return;
        var prof = Active.Remote;
        var panel = Active;   // fixed before the operation starts
        string path = RemoteClient.RemoteJoin(Active.CurrentPath, name.Trim());
        RemoteRun(Tr("Working…"), ct => RemoteClient.MkdirAsync(prof, path, ct), () => panel.RefreshList());
    }

    void RemoteRename()
    {
        var sel = Active.GetSelected();
        if (sel.Count != 1) { Err(Tr("Select exactly one item to rename.")); return; }
        var it = sel[0];
        string nn = InputDialog.Show(this, Tr("Rename"), Fmt("Rename \"{0}\" to:", it.Name), it.Name, !it.IsDir);
        if (string.IsNullOrWhiteSpace(nn) || nn == it.Name) return;
        var prof = Active.Remote;
        var panel = Active;   // fixed before the operation starts
        string from = it.FullPath;
        string to = RemoteClient.RemoteJoin(Active.CurrentPath, nn.Trim());
        RemoteRun(Tr("Working…"), ct => RemoteClient.RenameAsync(prof, from, to, ct), () => panel.RefreshList());
    }

    void RemoteDelete()
    {
        var sel = Active.GetSelected();
        if (sel.Count == 0) return;
        string what = sel.Count == 1 ? "\"" + sel[0].Name + "\"" : Fmt("{0} items", sel.Count);
        if (MessageBox.Show(this, Fmt("Delete {0} on the server?", what), Tr("Delete"),
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        var prof = Active.Remote;
        var panel = Active;   // fixed before the operation starts
        var paths = sel.Select(x => (Path: x.FullPath, IsDir: x.IsDir)).ToList();
        RemoteRun(Tr("Working…"), async ct =>
        {
            foreach (var it in paths) await RemoteClient.DeleteAsync(prof, it.Path, it.IsDir, ct);
        }, () => panel.RefreshList());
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
        string downloads = Path.Combine(home, Tr("Downloads"));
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
        // remote paths are only valid during the connection: a remote panel restarts in the home folder
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        settings.LeftTabs = left.Remote == null ? left.TabPaths : new List<string> { home };
        settings.RightTabs = right.Remote == null ? right.TabPaths : new List<string> { home };
        settings.LeftActiveTab = left.ActiveTab;
        settings.RightActiveTab = right.ActiveTab;
        settings.LeftActive = Active == left;
        settings.Maximized = WindowState == FormWindowState.Maximized;
        var b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        settings.X = b.X; settings.Y = b.Y; settings.W = b.Width; settings.H = b.Height;
        if (!settingsImported) settings.Save();   // an imported file must not be overwritten by the old values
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

    void ShowOptions()
    {
        using var f = new OptionsForm(ThemeManager.FontSize, Loc.Language);
        if (f.ShowDialog(this) != DialogResult.OK) return;

        bool langChanged = f.LanguageCode != Loc.Language;
        settings.Language = f.LanguageCode;
        settings.FontSize = f.FontSize;
        settings.Save();
        if (f.FontSize != ThemeManager.FontSize)
        {
            ThemeManager.SetFontSize(f.FontSize);
            ThemeManager.Set(ThemeManager.Current.Dark);
        }
        if (langChanged)
            MessageBox.Show(this, Tr("The language change takes effect after restarting File Commander."),
                "File Commander", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    static string Describe(List<FileItem> sel) =>
        sel.Count == 1 ? $"\"{sel[0].Name}\"" :
        Fmt("{0} items ({1} files, {2} folders)", sel.Count, sel.Count(x => !x.IsDir), sel.Count(x => x.IsDir));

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
            case Keys.Control | Keys.Shift | Keys.P: ShowCommandSearch(); return true;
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

        var file = new ToolStripMenuItem(Tr("&File"));
        file.DropDownItems.AddRange(new ToolStripItem[]
        {
            MI(Tr("Open"), "Enter", () => Active.OpenFocused(), Glyph.OpenWith),
            MI(Tr("Open with…"), "", OpenWith, Glyph.OpenWith),
            MI(Tr("View"), "F3", View, Glyph.View),
            MI(Tr("Edit"), "F4", Edit, Glyph.Edit),
            new ToolStripSeparator(),
            MI(Tr("Copy…"), "F5", () => CopyMove(false), Glyph.Copy, IconTint.Accent),
            MI(Tr("Move / Rename…"), "F6", () => CopyMove(true), Glyph.Move, IconTint.Accent),
            MI(Tr("Rename…"), "F2", Rename, Glyph.Rename),
            MI(Tr("New folder…"), "F7", MakeDir, Glyph.NewFolder, IconTint.Amber),
            MI(Tr("New file…"), "Shift+F4", NewFile, Glyph.NewFile),
            MI(Tr("Delete (Recycle Bin)"), "F8 / Del", () => Delete(false), Glyph.Delete, IconTint.Red),
            MI(Tr("Delete permanently"), "Shift+Del", () => Delete(true), '\uE74D'),
            new ToolStripSeparator(),
            MI(Tr("Pack to ZIP…"), "Alt+F5", Pack, Glyph.Zip),
            MI(Tr("Unpack ZIP…"), "Alt+F9", Unpack, Glyph.Unzip),
            MI(Tr("Pack to TAR…"), "", () => PackArchive(false), Glyph.Zip),
            MI(Tr("Pack to TAR.GZ…"), "", () => PackArchive(true), Glyph.Zip),
            MI(Tr("Unpack TAR / TGZ…"), "", UnpackTar, Glyph.Unzip),
            new ToolStripSeparator(),
            MI(Tr("Encrypt…"), "", Encrypt, ''),
            MI(Tr("Decrypt…"), "", Decrypt, ''),
            MI(Tr("Checksums (MD5/SHA)…"), "", Checksum, Glyph.Checksum),
            new ToolStripSeparator(),
            MI(Tr("Properties"), "Alt+Enter", Properties, Glyph.Info),
            new ToolStripSeparator(),
            MI(Tr("Exit"), "Alt+F4", Close, Glyph.Exit)
        });

        var mark = new ToolStripMenuItem(Tr("&Mark"));
        mark.DropDownItems.AddRange(new ToolStripItem[]
        {
            MI(Tr("Select all"), "Ctrl+A", () => Active.SelectAll(), '\uE73A'),
            MI(Tr("Deselect all"), "", () => Active.DeselectAll(), '\uE8BB'),
            MI(Tr("Select group…"), "Num +", () => Active.SelectGroup(true), '\uE81D'),
            MI(Tr("Deselect group…"), "Num -", () => Active.SelectGroup(false), '\uE8BB'),
            MI(Tr("Invert selection"), "Num *", () => Active.InvertSelection(), '\uE8B1'),
            MI(Tr("Select same extension"), "", () => Active.SelectSameExt(), '\uE8FD'),
            new ToolStripSeparator(),
            MI(Tr("Compare directories"), "Shift+F2", CompareDirs, Glyph.CompareDirs),
            new ToolStripSeparator(),
            MI(Tr("Copy to clipboard"), "Ctrl+C", () => ClipboardSet(false), Glyph.Copy),
            MI(Tr("Cut to clipboard"), "Ctrl+X", () => ClipboardSet(true), Glyph.Cut),
            MI(Tr("Paste from clipboard"), "Ctrl+V", ClipboardPaste, Glyph.Paste),
            MI(Tr("Copy full path(s)"), "Ctrl+Shift+C", () => CopyPaths(true), Glyph.Copy),
            MI(Tr("Copy name(s)"), "", () => CopyPaths(false), Glyph.Copy)
        });

        var cmds = new ToolStripMenuItem(Tr("&Commands"));
        cmds.DropDownItems.AddRange(new ToolStripItem[]
        {
            MI(Tr("Search commands…"), "Ctrl+Shift+P", ShowCommandSearch, Glyph.Find),
            new ToolStripSeparator(),
            MI(Tr("Find files…"), "Alt+F7", Search, Glyph.Find),
            MI(Tr("Multi-Rename tool…"), "Ctrl+M", MultiRename, Glyph.Rename),
            MI(Tr("Compare files by content…"), "", CompareFiles, Glyph.CompareFiles),
            MI(Tr("Synchronize directories…"), "", Sync, Glyph.Sync),
            MI(Tr("Disk usage (TreeSize)…"), "Ctrl+Shift+S", TreeSize, Glyph.Pie, IconTint.Accent),
            MI(Tr("Calculate folder sizes"), "Alt+Shift+Enter", () => Active.CalcAllSizes(), '\uE9D9'),
            MI(Tr("Quick filter"), "Ctrl+F", () => Active.ShowFilter(), Glyph.Filter),
            new ToolStripSeparator(),
            MI(Tr("Swap panels"), "Ctrl+U", Swap, Glyph.Swap),
            MI(Tr("Target = Source"), "", () => Other.Navigate(Active.CurrentPath), '\uE72A'),
            MI(Tr("Open folder in left panel"), "Ctrl+Left", () => OpenInSide(left), '\uE8DE'),
            MI(Tr("Open folder in right panel"), "Ctrl+Right", () => OpenInSide(right), '\uE8DE'),
            new ToolStripSeparator(),
            MI(Tr("Favorites / recent folders"), "Ctrl+D", ShowFavorites, Glyph.Star, IconTint.Amber),
            new ToolStripSeparator(),
            MI(Tr("Open in Explorer"), "", OpenExplorer, Glyph.Explorer),
            MI(Tr("Command prompt here"), "", OpenCmd, Glyph.Terminal),
            MI(Tr("PowerShell here"), "", OpenPowerShell, Glyph.Terminal),
            MI(Tr("Windows Terminal here"), "", OpenTerminal, Glyph.Terminal)
        });

        var remote = new ToolStripMenuItem(Tr("&Remote"));
        remote.DropDownItems.AddRange(new ToolStripItem[]
        {
            MI(Tr("Connect (SFTP / SCP)…"), "", ShowRemote, '\uE774'),
            MI(Tr("Disconnect remote panel"), "", Disconnect, Glyph.Close)
        });

        var view = new ToolStripMenuItem(Tr("&View"));
        miHidden = MI(Tr("Show hidden / system files"), "Ctrl+H", ToggleHidden);
        miTiles = MI(Tr("Tile view with image preview"), "", ToggleTiles, '');
        miTiles.Checked = FilePanel.TileMode;
        miHidden.Checked = settings.ShowHidden;
        miDark = MI(Tr("Dark mode"), "Ctrl+Shift+D", ToggleTheme);
        ToolStripMenuItem miHover = null;
        miHover = MI(Tr("Image preview on mouse hover"), "", () =>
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
            miTiles,
            miHover,
            MI(Tr("Refresh"), "Ctrl+R", RefreshBoth, Glyph.Refresh),
            new ToolStripSeparator(),
            MI(Tr("New tab"), "Ctrl+T", () => Active.NewTab(), Glyph.Add),
            MI(Tr("Close tab"), "Ctrl+W", () => Active.CloseTab(), Glyph.Close),
            MI(Tr("Next tab"), "Ctrl+Tab", () => Active.NextTab(1), '\uE72A'),
            new ToolStripSeparator(),
            MI(Tr("Sort by name"), "Ctrl+F3", () => Active.SetSort(SortField.Name, true), '\uE8FD'),
            MI(Tr("Sort by extension"), "Ctrl+F4", () => Active.SetSort(SortField.Ext, true), '\uE8FD'),
            MI(Tr("Sort by date"), "Ctrl+F5", () => Active.SetSort(SortField.Date, true), '\uE8FD'),
            MI(Tr("Sort by size"), "Ctrl+F6", () => Active.SetSort(SortField.Size, true), '\uE8FD')
        });

        var opts = new ToolStripMenuItem(Tr("&Options"));
        opts.DropDownItems.AddRange(new ToolStripItem[]
        {
            MI(Tr("Language and font size…"), "", ShowOptions, Glyph.Settings),
            new ToolStripSeparator(),
            MI(Tr("Export settings…"), "", ExportSettings, ''),
            MI(Tr("Import settings…"), "", ImportSettings, ''),
            new ToolStripSeparator(),
            MI(Tr("External editor (F4)…"), "", SetEditor, Glyph.Edit),
            MI(Tr("Open settings folder"), "", () => Process.Start(new ProcessStartInfo("explorer.exe", Util.Quote(Path.GetDirectoryName(AppSettings.FilePath)!)) { UseShellExecute = true }), Glyph.Settings)
        });

        var help = new ToolStripMenuItem(Tr("&Help"));
        help.DropDownItems.AddRange(new ToolStripItem[]
        {
            MI(Tr("Keyboard shortcuts"), "F1", ShowHelp, Glyph.Keyboard),
            MI(Tr("About File Commander"), "", ShowAbout, Glyph.Info)
        });

        ms.Items.AddRange(new ToolStripItem[] { file, mark, cmds, remote, view, opts, help });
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

        B(Tr("Refresh"), Tr("Refresh (Ctrl+R)"), RefreshBoth, Glyph.Refresh, iconOnly: true);
        B("Back", Tr("Back (Alt+Left)"), () => Active.GoBack(), Glyph.Back, iconOnly: true);
        B("Forward", Tr("Forward (Alt+Right)"), () => Active.GoForward(), Glyph.Forward, iconOnly: true);
        B("Up", Tr("Parent folder (Backspace)"), () => Active.GoUp(), Glyph.Up, iconOnly: true);
        B(Tr("New tab"), Tr("New tab (Ctrl+T)"), () => Active.NewTab(), Glyph.Add, iconOnly: true);
        Sep();
        B(Tr("View"), Tr("View file (F3)"), View, Glyph.View);
        B(Tr("Edit"), Tr("Edit file (F4)"), Edit, Glyph.Edit);
        B(Tr("Copy"), Tr("Copy to other panel (F5)"), () => CopyMove(false), Glyph.Copy, IconTint.Accent);
        B(Tr("Move"), Tr("Move to other panel (F6)"), () => CopyMove(true), Glyph.Move, IconTint.Accent);
        B(Tr("Folder"), Tr("Create folder (F7)"), MakeDir, Glyph.NewFolder, IconTint.Amber);
        B(Tr("Delete"), Tr("Delete to Recycle Bin (F8 / Del)"), () => Delete(false), Glyph.Delete, IconTint.Red);
        Sep();
        B("Find", Tr("Find files (Alt+F7)"), Search, Glyph.Find);
        B(Tr("Rename"), Tr("Multi-Rename tool (Ctrl+M)"), MultiRename, Glyph.Rename);
        B(Tr("Compare"), Tr("Compare directories – mark differences (Shift+F2)"), CompareDirs, Glyph.CompareDirs);
        B("Sync", Tr("Synchronize directories"), Sync, Glyph.Sync, IconTint.Green);
        B("Diff", Tr("Compare two files by content"), CompareFiles, Glyph.CompareFiles);
        B("TreeSize", Tr("Disk usage – which folders use the most space (Ctrl+Shift+S)"), TreeSize, Glyph.Pie, IconTint.Accent);
        Sep();
        B("Zip", Tr("Pack selected files to ZIP (Alt+F5)"), Pack, Glyph.Zip);
        B("Unzip", Tr("Unpack ZIP archive (Alt+F9)"), Unpack, Glyph.Unzip);
        B("Checksum", Tr("MD5 / SHA checksums"), Checksum, Glyph.Checksum, iconOnly: true);
        Sep();
        tbHidden = B("Hidden", Tr("Show hidden / system files (Ctrl+H)"), ToggleHidden, Glyph.Hidden, iconOnly: true);
        tbHidden.Checked = settings.ShowHidden;
        B("Swap", Tr("Swap panels (Ctrl+U)"), Swap, Glyph.Swap, iconOnly: true);
        B("Terminal", Tr("Open command prompt here"), OpenCmd, Glyph.Terminal, iconOnly: true);
        B("Explorer", Tr("Open current folder in Explorer"), OpenExplorer, Glyph.Explorer, iconOnly: true);

        tbTheme = B(Tr("Dark"), Tr("Switch to dark mode (Ctrl+Shift+D)"), ToggleTheme, Glyph.Moon, IconTint.Amber);
        tbTheme.Alignment = ToolStripItemAlignment.Right;
        return ts;
    }

    ContextMenuStrip BuildContextMenu()
    {
        var c = new ContextMenuStrip();
        c.Items.AddRange(new ToolStripItem[]
        {
            MI(Tr("Open"), "Enter", () => Active.OpenFocused(), Glyph.OpenWith),
            MI(Tr("Open with…"), "", OpenWith, Glyph.OpenWith),
            MI(Tr("View"), "F3", View, Glyph.View),
            MI(Tr("Edit"), "F4", Edit, Glyph.Edit),
            new ToolStripSeparator(),
            MI(Tr("Cut"), "Ctrl+X", () => ClipboardSet(true), Glyph.Cut),
            MI(Tr("Copy"), "Ctrl+C", () => ClipboardSet(false), Glyph.Copy),
            MI(Tr("Paste"), "Ctrl+V", ClipboardPaste, Glyph.Paste),
            MI(Tr("Copy full path"), "Ctrl+Shift+C", () => CopyPaths(true), Glyph.Copy),
            MI(Tr("Copy name"), "", () => CopyPaths(false), Glyph.Copy),
            new ToolStripSeparator(),
            MI(Tr("Copy to other panel…"), "F5", () => CopyMove(false), Glyph.Copy, IconTint.Accent),
            MI(Tr("Move to other panel…"), "F6", () => CopyMove(true), Glyph.Move, IconTint.Accent),
            MI(Tr("Rename…"), "F2", Rename, Glyph.Rename),
            MI(Tr("Delete"), "Del", () => Delete(false), Glyph.Delete, IconTint.Red),
            new ToolStripSeparator(),
            MI(Tr("New folder…"), "F7", MakeDir, Glyph.NewFolder, IconTint.Amber),
            MI(Tr("New file…"), "Shift+F4", NewFile, Glyph.NewFile),
            new ToolStripSeparator(),
            MI(Tr("Pack to ZIP…"), "Alt+F5", Pack, Glyph.Zip),
            MI(Tr("Unpack ZIP…"), "Alt+F9", Unpack, Glyph.Unzip),
            MI(Tr("Pack to TAR…"), "", () => PackArchive(false), Glyph.Zip),
            MI(Tr("Pack to TAR.GZ…"), "", () => PackArchive(true), Glyph.Zip),
            MI(Tr("Unpack TAR / TGZ…"), "", UnpackTar, Glyph.Unzip),
            new ToolStripSeparator(),
            MI(Tr("Encrypt…"), "", Encrypt, ''),
            MI(Tr("Decrypt…"), "", Decrypt, ''),
            MI(Tr("Checksums…"), "", Checksum, Glyph.Checksum),
            MI(Tr("Calculate folder size"), "Space", () => { var f = Active.FocusedItem; if (f is { IsDir: true }) Active.CalcSize(f); }, '\uE9D9'),
            MI(Tr("Analyze disk usage (TreeSize)…"), "Ctrl+Shift+S", TreeSize, Glyph.Pie, IconTint.Accent),
            new ToolStripSeparator(),
            MI(Tr("Show in Explorer"), "", OpenExplorer, Glyph.Explorer),
            MI(Tr("Command prompt here"), "", OpenCmd, Glyph.Terminal),
            new ToolStripSeparator(),
            MI(Tr("Properties"), "Alt+Enter", Properties, Glyph.Info)
        });
        return c;
    }

    // =====================================================================
    //  File commands
    // =====================================================================
    void View()
    {
        if (RemoteBlocked("View")) return;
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
        if (RemoteBlocked("Edit")) return;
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
        catch (Exception ex) { Err(Fmt("Cannot start editor '{0}':\n{1}", settings.Editor, ex.Message)); }
    }

    void OpenWith()
    {
        if (RemoteBlocked("Open with…")) return;
        var f = Active.FocusedItem;
        if (f == null || f.IsDir) return;
        Native.ShellVerb(Handle, f.FullPath, "openas");
    }

    void Properties()
    {
        if (RemoteBlocked("Properties")) return;
        var f = Active.FocusedItem;
        string p = f == null || f.IsParent ? Active.CurrentPath : f.FullPath;
        Native.ShellVerb(Handle, p, "properties");
    }

    void NewFile()
    {
        if (RemoteBlocked("New file…")) return;
        var name = InputDialog.Show(this, Tr("New file"), Tr("File name:"), Tr("New Text Document.txt"), true);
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
        if (Active.Remote != null) { RemoteMakeDir(); return; }
        var name = InputDialog.Show(this, Tr("New folder"), Tr("Folder name (use \\ to create nested folders):"), "New Folder");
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
        if (Active.Remote != null) { RemoteRename(); return; }
        var sel = Active.GetSelected();
        if (sel.Count == 0) return;
        if (sel.Count > 1) { MultiRename(); return; }
        var it = sel[0];
        var nn = InputDialog.Show(this, Tr("Rename"), Fmt("Rename \"{0}\" to:", it.Name), it.Name, !it.IsDir);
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
        if (left.Remote != null || right.Remote != null) { RemoteCopy(move); return; }
        var sel = Active.GetSelected();
        if (sel.Count == 0) return;
        string verb = move ? Tr("Move") : Tr("Copy");
        string input = InputDialog.Show(this, move ? Tr("Move / Rename") : Tr("Copy"),
            Fmt("{0} {1} to:", verb, Describe(sel)), Util.WithSep(Other.CurrentPath));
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
        if (Active.Remote != null) { RemoteDelete(); return; }
        var sel = Active.GetSelected();
        if (sel.Count == 0) return;
        var paths = sel.Select(x => x.FullPath).ToList();
        bool recycle = !permanent && Util.SupportsRecycleBin(paths[0]);
        string msg = recycle
            ? Fmt("Move {0} to the Recycle Bin?", Describe(sel))
            : (permanent ? "" : Tr("This location has no Recycle Bin.\n\n")) + Fmt("PERMANENTLY delete {0}?\nThis cannot be undone.", Describe(sel));
        if (MessageBox.Show(this, msg, Tr("Delete"), MessageBoxButtons.YesNo,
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
        if (RemoteBlocked("Pack to ZIP…")) return;
        var sel = Active.GetSelected();
        if (sel.Count == 0) return;
        string name = sel.Count == 1 ? sel[0].BaseName : Util.TabTitle(Active.CurrentPath).Trim('\\', ':');
        if (string.IsNullOrWhiteSpace(name)) name = "archive";
        var dest = InputDialog.Show(this, Tr("Pack to ZIP"), Fmt("Pack {0} into:", Describe(sel)), Path.Combine(Other.CurrentPath, name + ".zip"), true);
        if (string.IsNullOrWhiteSpace(dest)) return;
        dest = Path.GetFullPath(Path.Combine(Active.CurrentPath, dest.Trim().Trim('"')));
        if (File.Exists(dest) && MessageBox.Show(this, Fmt("{0}\nalready exists. Overwrite?", dest), Tr("Pack"),
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        FileOperation.Start(this, OpKind.Pack, sel.Select(x => x.FullPath).ToList(), dest, null, RefreshBoth);
    }

    void Unpack()
    {
        if (RemoteBlocked("Unpack ZIP…")) return;
        var sel = Active.GetSelected().Where(x => !x.IsDir).ToList();
        var zips = sel.Where(x => x.Ext.Equals("zip", StringComparison.OrdinalIgnoreCase)).ToList();
        if (zips.Count == 0 && sel.Count == 1) zips = sel; // try any single file (jar, nupkg, docx …)
        if (zips.Count == 0) { Err(Tr("Select one or more ZIP archives.")); return; }
        string def = zips.Count == 1 ? Path.Combine(Other.CurrentPath, zips[0].BaseName) : Other.CurrentPath;
        var dest = InputDialog.Show(this, Tr("Unpack"), Fmt("Unpack {0} to folder:", Describe(zips)), def);
        if (string.IsNullOrWhiteSpace(dest)) return;
        dest = Path.GetFullPath(Path.Combine(Active.CurrentPath, dest.Trim().Trim('"')));
        FileOperation.Start(this, OpKind.Unpack, zips.Select(x => x.FullPath).ToList(), dest, null, RefreshBoth);
    }

    static bool IsTarName(string name) =>
        name.EndsWith(".tar", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase);

    static string StripTarName(string name) =>
        name.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase) ? name[..^7] :
        name.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".tar", StringComparison.OrdinalIgnoreCase) ? name[..^4] :
        name;

    void PackArchive(bool gz)
    {
        var sel = Active.GetSelected();
        if (sel.Count == 0) return;
        string name = sel.Count == 1 ? sel[0].BaseName : Util.TabTitle(Active.CurrentPath).Trim('\\', ':');
        if (string.IsNullOrWhiteSpace(name)) name = "archive";
        var dest = InputDialog.Show(this, gz ? Tr("Pack to TAR.GZ") : Tr("Pack to TAR"), Fmt("Pack {0} into:", Describe(sel)),
            Path.Combine(Other.CurrentPath, name + (gz ? ".tar.gz" : ".tar")));
        if (string.IsNullOrWhiteSpace(dest)) return;
        dest = Path.GetFullPath(Path.Combine(Active.CurrentPath, dest.Trim().Trim('"')));
        if (File.Exists(dest) && MessageBox.Show(this, Fmt("{0}\nalready exists. Overwrite?", dest), Tr("Pack"),
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        FileOperation.Start(this, gz ? OpKind.PackTarGz : OpKind.PackTar, sel.Select(x => x.FullPath).ToList(), dest, null, RefreshBoth);
    }

    void UnpackTar()
    {
        if (RemoteBlocked("Unpack TAR / TGZ…")) return;
        var archives = Active.GetSelected().Where(x => !x.IsDir && IsTarName(x.Name)).ToList();
        if (archives.Count == 0) { Err(Tr("Select one or more TAR or TGZ archives.")); return; }
        string def = archives.Count == 1 ? Path.Combine(Other.CurrentPath, StripTarName(archives[0].Name)) : Other.CurrentPath;
        var dest = InputDialog.Show(this, Tr("Unpack"), Fmt("Unpack {0} to folder:", Describe(archives)), def);
        if (string.IsNullOrWhiteSpace(dest)) return;
        dest = Path.GetFullPath(Path.Combine(Active.CurrentPath, dest.Trim().Trim('"')));
        FileOperation.Start(this, OpKind.UnpackTar, archives.Select(x => x.FullPath).ToList(), dest, null, RefreshBoth);
    }

    void Encrypt()
    {
        if (RemoteBlocked("Encrypt…")) return;
        var files = Active.GetSelected().Where(x => !x.IsDir).ToList();
        if (files.Count == 0) { Err(Tr("Select one or more files.")); return; }
        string pw = PasswordDialog.Show(this, Tr("Encrypt"), Tr("Password for encryption:"), true);
        if (pw == null) return;
        FileOperation.Start(this, OpKind.Encrypt, files.Select(x => x.FullPath).ToList(), null, null, RefreshBoth, pw);
    }

    void Decrypt()
    {
        if (RemoteBlocked("Decrypt…")) return;
        var files = Active.GetSelected().Where(x => !x.IsDir).ToList();
        if (files.Count == 0) { Err(Tr("Select one or more files.")); return; }
        string pw = PasswordDialog.Show(this, Tr("Decrypt"), Tr("Password for decryption:"), false);
        if (pw == null) return;
        FileOperation.Start(this, OpKind.Decrypt, files.Select(x => x.FullPath).ToList(), null, null, RefreshBoth, pw);
    }

    void Checksum()
    {
        if (RemoteBlocked("Checksums…")) return;
        var sel = Active.GetSelected();
        if (sel.Count == 0) return;
        new ChecksumForm(sel.Select(x => x.FullPath).ToList()).Show(this);
    }

    // =====================================================================
    //  Clipboard
    // =====================================================================
    void ClipboardSet(bool cut)
    {
        if (RemoteBlocked("Copy to clipboard")) return;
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
        if (RemoteBlocked("Paste from clipboard")) return;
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
        if (RemoteBlocked("Compare directories")) return;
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
            Fmt("Left panel:   {0} newer,  {1} only here", nL, uL) + "\n" +
            Fmt("Right panel:  {0} newer,  {1} only here", nR, uR) + "\n" +
            Fmt("Same date but different size:  {0}", diff) + "\n" +
            Fmt("Identical:  {0}", eq) + "\n\n" +
            "Newer and unique files are now selected in both panels — press F5 to copy them across.\n\n" +
            "Colors:  red = newer,  green = only here,  orange = size differs,  gray = older",
            Tr("Compare directories"), MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    void CompareFiles()
    {
        if (RemoteBlocked("Compare files by content…")) return;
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

    void Sync()
    {
        if (RemoteBlocked("Synchronize directories…")) return;
        new SyncForm(left.CurrentPath, right.CurrentPath, RefreshBoth).Show(this);
    }

    void TreeSize()
    {
        var f = Active.FocusedItem;
        string path = f is { IsDir: true, IsParent: false } && Active.GetSelected().Count <= 1 ? f.FullPath : Active.CurrentPath;
        var target = Active;
        // on a remote panel, du runs on the server (see RemoteSizeScanner)
        new TreeSizeForm(path, (dir, name) =>
        {
            target.Navigate(dir, true, name);
            Activate();
            SetActive(target);
            target.FocusList();
        }, target.Remote).Show(this);
    }

    void Search()
    {
        if (RemoteBlocked("Find files…")) return;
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
        if (RemoteBlocked("Multi-Rename tool…")) return;
        var sel = Active.GetSelected();
        if (sel.Count == 0) return;
        using var f = new MultiRenameForm(sel.Select(x => x.FullPath).ToList());
        f.ShowDialog(this);
        Active.RefreshList();
    }

    void Swap()
    {
        if (RemoteBlocked("Swap panels")) return;
        string a = left.CurrentPath, b = right.CurrentPath;
        left.Navigate(b);
        right.Navigate(a);
    }

    void OpenInSide(FilePanel target)
    {
        if (RemoteBlocked("Open folder in left panel")) return;
        var src = target == left ? right : left;
        var f = src.FocusedItem;
        string p = f != null && f.IsDir && !f.IsParent && src == Active ? f.FullPath : src.CurrentPath;
        target.Navigate(p);
    }

    bool settingsImported;

    /// <summary>Options → Export settings: writes the current settings to a file of your choice.</summary>
    void ExportSettings()
    {
        using var d = new SaveFileDialog { Filter = "JSON|*.json|" + Tr("All files") + "|*.*", FileName = "File-Commander-settings.json" };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        try { settings.ExportTo(d.FileName); }
        catch (Exception ex) { Err(ex.Message); }
    }

    /// <summary>Options → Import settings: replaces the settings with a file; takes effect after a restart.</summary>
    void ImportSettings()
    {
        using var d = new OpenFileDialog { Filter = "JSON|*.json|" + Tr("All files") + "|*.*", CheckFileExists = true };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            AppSettings.ReadFrom(d.FileName);   // validate before touching the saved settings
            Directory.CreateDirectory(AppSettings.FolderPath);
            File.Copy(d.FileName, AppSettings.FilePath, true);
        }
        catch { Err(Tr("The file is not a valid settings file.")); return; }
        settingsImported = true;
        if (MessageBox.Show(this, Tr("Settings imported. Restart File Commander now to apply them?"), "File Commander",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
        {
            System.Diagnostics.Process.Start(Environment.ProcessPath!);
            Close();
        }
    }

    /// <summary>View → Tile view with image preview: switches both panels between the details list and tiles.</summary>
    void ToggleTiles()
    {
        FilePanel.TileMode = !FilePanel.TileMode;
        settings.PanelTiles = FilePanel.TileMode;
        settings.Save();
        if (miTiles != null) miTiles.Checked = FilePanel.TileMode;
        left.ApplyView();
        right.ApplyView();
        RefreshBoth();
    }

    void ToggleHidden()
    {
        settings.ShowHidden = FilePanel.ShowHidden = !FilePanel.ShowHidden;
        miHidden.Checked = tbHidden.Checked = settings.ShowHidden;
        RefreshBoth();
    }

    void SetEditor()
    {
        var e = InputDialog.Show(this, Tr("External editor"), Tr("Program used by F4 (e.g. notepad.exe, code, notepad++.exe):"), settings.Editor);
        if (string.IsNullOrWhiteSpace(e)) return;
        settings.Editor = e.Trim();
        settings.Save();
    }

    void ShowFavorites()
    {
        var m = new ContextMenuStrip { Font = ThemeManager.UiFont };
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
        Special(Tr("Desktop"), Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        Special(Tr("Documents"), Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        Special(Tr("Downloads"), Path.Combine(home, Tr("Downloads")));
        Special(Tr("User folder"), home);
        Special(Tr("OneDrive"), Environment.GetEnvironmentVariable(Tr("OneDrive")));
        Special(Tr("AppData"), Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
        Special(Tr("Temp"), Path.GetTempPath().TrimEnd('\\'));

        var recent = new ToolStripMenuItem(Tr("Recent folders"));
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
            m.Items.Add(Tr("Add current folder to favorites"), null, (s, e) => { settings.Favorites.Add(cur); settings.Save(); });
        else
            m.Items.Add(Tr("Remove current folder from favorites"), null, (s, e) =>
            {
                settings.Favorites.RemoveAll(f => Util.SamePath(f, cur));
                settings.Save();
            });
        m.Closed += (s, e) => BeginInvoke(new Action(m.Dispose));
        m.Show(Active.MenuAnchor);
    }

    void OpenExplorer()
    {
        if (RemoteBlocked("Open in Explorer")) return;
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
        if (RemoteBlocked("Command prompt here")) return;
        try { StartIn("cmd.exe"); } catch (Exception ex) { Err(ex.Message); }
    }

    void OpenPowerShell()
    {
        if (RemoteBlocked("PowerShell here")) return;
        try { StartIn("pwsh.exe"); }
        catch
        {
            try { StartIn("powershell.exe"); } catch (Exception ex) { Err(ex.Message); }
        }
    }

    void OpenTerminal()
    {
        if (RemoteBlocked("Windows Terminal here")) return;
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
        if (RemoteBlocked("Command line")) return;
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
    static readonly string HelpEn = """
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
              Ctrl+Shift+P        Search commands by name and run one
              Ctrl+H              Show / hide hidden files
              Ctrl+R              Refresh
              Ctrl+F3..F6         Sort by name / ext / date / size

            Command line (bottom)
              Runs commands in the current folder (cmd /k). "cd <dir>" and "d:" navigate.
              Ctrl+Enter in a panel inserts the file name into the command line.
            """;

    static readonly string HelpDe = """
            DATEI-COMMANDER – TASTENKÜRZEL
            ==============================

            Navigation
              Tab                 Zwischen linkem und rechtem Fenster wechseln
              Enter               Ordner öffnen / Datei starten
              Rücktaste           Übergeordneter Ordner
              Alt+Links / Rechts  Verlauf zurück / vorwärts  (auch Maus-Zurück/Vor-Tasten)
              Strg+Links / Rechts Ordner unter dem Cursor (sonst aktueller Ordner) im linken / rechten Fenster zeigen
              Strg+U              Fenster tauschen
              Strg+D              Favoriten, Spezialordner, letzte Ordner
              Strg+T / Strg+W     Neuer Tab / Tab schließen  (Mittelklick auf einen Tab schließt ihn)
              Strg+Tab            Nächster Tab
              Buchstaben tippen   Zur Datei springen, die mit diesen Buchstaben beginnt
              Strg+F              Schnellfilter (Platzhalter erlaubt, Esc schließt)

            Auswahl
              Einfg               Auswahl umschalten und nach unten gehen
              Leertaste           Auswahl umschalten  (bei Ordnern: Größe berechnen)
              Umschalt/Strg+Klick Übliche Mehrfachauswahl
              Strg+A              Alle auswählen
              Num + / Num -       Gruppe per Maske auswählen / abwählen (*.txt;*.log, !*.bak)
              Num *               Auswahl umkehren

            Dateioperationen
              F2 / Umschalt+F6    Umbenennen  (mehrere ausgewählt → Mehrfach-Umbenennen)
              F3                  Anzeigen (Text / Hex / Bild; N/P = nächste/vorherige Datei)
              F4                  Im externen Editor bearbeiten   Umschalt+F4  Neue Datei
              F5                  In anderes Fenster kopieren     F6  Verschieben / umbenennen
              F7                  Neuer Ordner  (verschachtelt: a\b\c)
              F8 / Entf           In den Papierkorb löschen       Umschalt+Entf  Endgültig löschen
              Strg+C / X / V      Kopieren / ausschneiden / einfügen (funktioniert mit dem Explorer)
              Strg+Umschalt+C     Vollständige Pfade als Text kopieren
              Alt+Enter           Eigenschaften
              Alt+F5 / Alt+F9     Als ZIP packen / ZIP entpacken
              Drag & Drop         Kopieren (Umschalt halten zum Verschieben), auch zum und vom Explorer

            Werkzeuge
              Alt+F7              Dateien suchen (Namensmasken + Textinhalt)
              Strg+M              Mehrfach-Umbenennen ([N] [E] [C] [P] [JJJJMMTT]-Masken, Regex)
              Umschalt+F2         Ordner vergleichen (markiert neuere und nur vorhandene Dateien)
              Strg+Umschalt+S     Speicherplatz-Analyse (TreeSize): Ordnerbaum nach Größe, Kachelansicht,
                                  größte Dateien, Dateitypen; Entf = in den Papierkorb
              Menü Befehle        Ordner synchronisieren, Dateien inhaltlich vergleichen, Prüfsummen,
                                  Ordnergrößen, Terminal / Explorer hier
              Strg+Umschalt+P     Befehle nach Namen suchen und ausführen
              Strg+H              Versteckte Dateien ein-/ausblenden
              Strg+R              Aktualisieren
              Strg+F3..F6         Sortieren nach Name / Erweiterung / Datum / Größe

            Befehlszeile (unten)
              Führt Befehle im aktuellen Ordner aus (cmd /k). "cd <Ordner>" und "d:" wechseln den Ordner.
              Strg+Enter im Fenster fügt den Dateinamen in die Befehlszeile ein.
            """;

    void ShowHelp()
    {
        using var f = new TextForm(Tr("Keyboard shortcuts"), German ? HelpDe : HelpEn, new Size(760, 680));
        f.ShowDialog(this);
    }
}
