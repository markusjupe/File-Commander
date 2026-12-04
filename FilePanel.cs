using System.Reflection;

namespace FileCommander;

public class TabState
{
    public string Path = "";
    public List<string> History = new();
    public int HistIndex = -1;
}

public enum SortField { Name, Ext, Size, Date, Attr }

/// <summary>One side of the commander: drive bar, tabs, path bar, file list, status.</summary>
public class FilePanel : UserControl, IThemable
{
    public static bool ShowHidden;
    static readonly string[] ColumnNames = { "Name", "Ext", "Size", "Date", "Attr" };

    public event EventHandler PanelActivated;
    public event EventHandler PathChanged;
    public event Action<string[], string, bool> FilesDropped;
    public event Action<string> InsertToCommandLine;
    public event EventHandler FavoritesRequested;

    public readonly ListView LV;
    readonly ToolStrip tabBar;
    readonly List<TabState> tabList = new();
    int curTab = -1;
    bool isActive;
    readonly ToolStrip driveBar;
    readonly ToolStripLabel freeLabel = new() { Alignment = ToolStripItemAlignment.Right, Tag = "dim" };
    readonly TextBox pathBox;
    readonly Panel filterPanel;
    readonly TextBox filterBox;
    readonly Label statusLabel;
    Font boldCache;
    // bold variant of the current UI font, rebuilt when the font size changes
    Font boldFont { get { if (boldCache == null || boldCache.Size != Font.Size || !ReferenceEquals(boldCache.FontFamily, Font.FontFamily)) boldCache = new Font(Font, FontStyle.Bold); return boldCache; } }
    readonly ToolTip tips = new();
    readonly System.Windows.Forms.Timer refreshTimer = new() { Interval = 400 };
    readonly Dictionary<string, string> lastPathPerDrive = new(StringComparer.OrdinalIgnoreCase);

    List<FileItem> all = new();
    List<FileItem> items = new();
    SortField sortField = SortField.Name;
    bool sortDesc;
    FileSystemWatcher watcher;
    bool suppressFilter, navigating, statusPending;
    int navVersion, refreshVersion;
    string typeAhead = "";
    DateTime lastTypeTime;
    string lastMask = "*.*";
    readonly HoverPreviewer hover;

    public FilePanel()
    {


        // ---------- file list ----------
        LV = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            VirtualMode = true,
            HideSelection = false,
            MultiSelect = true,
            AllowDrop = true,
            BorderStyle = BorderStyle.None,
            SmallImageList = IconCache.List,
            HeaderStyle = ColumnHeaderStyle.Clickable
        };
        typeof(Control).GetProperty("DoubleBuffered", BindingFlags.NonPublic | BindingFlags.Instance)?.SetValue(LV, true);
        int[] widths = { 260, 55, 95, 125, 48 };
        for (int i = 0; i < ColumnNames.Length; i++)
            LV.Columns.Add(Tr(ColumnNames[i]), LogicalToDeviceUnits(widths[i]), i == 2 ? HorizontalAlignment.Right : HorizontalAlignment.Left);
        UpdateHeaders();

        LV.RetrieveVirtualItem += LV_RetrieveVirtualItem;
        LV.ColumnClick += (s, e) => SetSort((SortField)e.Column, true);
        LV.KeyDown += LV_KeyDown;
        LV.KeyPress += LV_KeyPress;
        LV.MouseDoubleClick += (s, e) =>
        {
            if (e.Button == MouseButtons.Left && LV.HitTest(e.Location).Item != null) OpenFocused();
        };
        LV.MouseUp += (s, e) =>
        {
            if (e.Button == MouseButtons.XButton1) GoBack();
            else if (e.Button == MouseButtons.XButton2) GoForward();
        };
        LV.Enter += (s, e) => PanelActivated?.Invoke(this, EventArgs.Empty);
        LV.SelectedIndexChanged += (s, e) => QueueStatus();
        LV.VirtualItemsSelectionRangeChanged += (s, e) => QueueStatus();
        hover = new HoverPreviewer(LV, i =>
            i < items.Count && !items[i].IsDir && ImagePreview.IsImage(items[i].Name) ? items[i].FullPath : null);
        LV.ItemDrag += LV_ItemDrag;
        LV.DragEnter += LV_DragOver;
        LV.DragOver += LV_DragOver;
        LV.DragDrop += LV_DragDrop;

        // ---------- quick filter ----------
        filterBox = new TextBox { Dock = DockStyle.Fill };
        var filterLabel = new Label { Text = Tr("Filter:"), AutoSize = true, Dock = DockStyle.Left, Padding = new Padding(4, 4, 2, 0) };
        var filterClose = new IconButton { Icon = new IconSpec(Glyph.Close), Borderless = true, Dock = DockStyle.Right, Width = 26, TabStop = false };
        filterClose.Click += (s, e) => HideFilter();
        filterPanel = new Panel { Dock = DockStyle.Top, Height = ThemeManager.Scale(25), Visible = false, Padding = new Padding(0, 1, 0, 1) };
        filterPanel.Controls.Add(filterBox);
        filterPanel.Controls.Add(filterClose);
        filterPanel.Controls.Add(filterLabel);
        filterBox.TextChanged += (s, e) => { if (!suppressFilter) Rebuild(FocusedItem?.Name, SelectedNames()); };
        filterBox.KeyDown += (s, e) =>
        {
            if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; HideFilter(); }
            else if (e.KeyCode is Keys.Enter or Keys.Down) { e.SuppressKeyPress = true; LV.Focus(); }
        };
        filterBox.Enter += (s, e) => PanelActivated?.Invoke(this, EventArgs.Empty);

        // ---------- path row ----------
        pathBox = new TextBox { Dock = DockStyle.Fill, Margin = new Padding(2, 2, 2, 1), BorderStyle = BorderStyle.FixedSingle, Tag = "path" };
        pathBox.KeyDown += (s, e) =>
        {
            if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Navigate(pathBox.Text); LV.Focus(); }
            else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; pathBox.Text = CurrentPath; LV.Focus(); }
        };
        pathBox.Enter += (s, e) =>
        {
            PanelActivated?.Invoke(this, EventArgs.Empty);
            BeginInvoke(new Action(pathBox.SelectAll));
        };
        var pathRow = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 6,
            RowCount = 1,
            Margin = Padding.Empty,
            Padding = new Padding(0, 1, 0, 1)
        };
        for (int i = 0; i < 6; i++)
            pathRow.ColumnStyles.Add(i == 4 ? new ColumnStyle(SizeType.Percent, 100) : new ColumnStyle(SizeType.AutoSize));
        pathRow.Controls.Add(NavButton(Glyph.Back, Tr("Back (Alt+Left)"), GoBack), 0, 0);
        pathRow.Controls.Add(NavButton(Glyph.Forward, Tr("Forward (Alt+Right)"), GoForward), 1, 0);
        pathRow.Controls.Add(NavButton(Glyph.Up, Tr("Parent folder (Backspace)"), GoUp), 2, 0);
        pathRow.Controls.Add(NavButton(Glyph.Drive, Tr("Root folder"), GoRoot), 3, 0);
        pathRow.Controls.Add(pathBox, 4, 0);
        pathRow.Controls.Add(NavButton(Glyph.Star, Tr("Favorites / recent folders (Ctrl+D)"), () => FavoritesRequested?.Invoke(this, EventArgs.Empty), IconTint.Amber), 5, 0);

        // ---------- tabs ----------
        tabBar = new ToolStrip
        {
            Dock = DockStyle.Top,
            GripStyle = ToolStripGripStyle.Hidden,
            RenderMode = ToolStripRenderMode.ManagerRenderMode,
            Padding = new Padding(2, 1, 2, 0),
            CanOverflow = true,
            Tag = "tabs"
        };

        // ---------- drives ----------
        driveBar = new ToolStrip
        {
            Dock = DockStyle.Top,
            GripStyle = ToolStripGripStyle.Hidden,
            RenderMode = ToolStripRenderMode.ManagerRenderMode,
            Padding = new Padding(1, 0, 1, 0),
            CanOverflow = true
        };

        statusLabel = new Label
        {
            Dock = DockStyle.Bottom,
            Height = ThemeManager.Scale(20),
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(4, 0, 0, 0),
            AutoEllipsis = true
        };

        // dock order: last added docks first
        Controls.Add(LV);
        Controls.Add(filterPanel);
        Controls.Add(pathRow);
        Controls.Add(tabBar);
        Controls.Add(driveBar);
        Controls.Add(statusLabel);

        refreshTimer.Tick += (s, e) => { refreshTimer.Stop(); RefreshList(); };
        ApplyView();
        RefreshDrives();
    }

    Button NavButton(char glyph, string tip, Action a, IconTint tint = IconTint.Fore)
    {
        var b = new IconButton
        {
            Icon = new IconSpec(glyph, tint),
            Borderless = true,
            Size = new Size(28, 25),
            Margin = new Padding(0, 0, 1, 0),
            TabStop = false
        };
        b.Click += (s, e) => { PanelActivated?.Invoke(this, EventArgs.Empty); a(); LV.Focus(); };
        tips.SetToolTip(b, tip);
        return b;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { watcher?.Dispose(); refreshTimer.Dispose(); }
        base.Dispose(disposing);
    }

    // =====================================================================
    //  Public state
    // =====================================================================
    TabState Current => curTab >= 0 && curTab < tabList.Count ? tabList[curTab] : null;
    public string CurrentPath => Current?.Path ?? "";
    public IReadOnlyList<FileItem> Items => items;
    public IReadOnlyList<FileItem> AllItems => all;
    public List<string> TabPaths => tabList.Select(t => t.Path).ToList();
    public int ActiveTab => curTab;
    public Point MenuAnchor => pathBox.PointToScreen(new Point(0, pathBox.Height));

    public IEnumerable<string> RecentDirs => tabList
        .SelectMany(t => t.History).Reverse()
        .Distinct(StringComparer.OrdinalIgnoreCase).Take(20);

    public FileItem FocusedItem
    {
        get
        {
            if (!LV.IsHandleCreated) return null;
            int i = Native.GetFocused(LV);
            return i >= 0 && i < items.Count ? items[i] : null;
        }
    }

    /// <summary>Selected items (without ".."); falls back to the item under the cursor.</summary>
    public List<FileItem> GetSelected()
    {
        var r = new List<FileItem>();
        foreach (int i in LV.SelectedIndices)
            if (i < items.Count && !items[i].IsParent) r.Add(items[i]);
        if (r.Count == 0)
        {
            var f = FocusedItem;
            if (f != null && !f.IsParent) r.Add(f);
        }
        return r;
    }

    List<string> SelectedNames()
    {
        var r = new List<string>();
        foreach (int i in LV.SelectedIndices) if (i < items.Count) r.Add(items[i].Name);
        return r;
    }

    public void SetActive(bool active)
    {
        isActive = active;
        var t = ThemeManager.Current;
        pathBox.BackColor = active ? t.Accent : t.InputBack;
        pathBox.ForeColor = active ? t.AccentFore : t.GrayText;
    }

    public void ApplyTheme(Theme t)
    {
        SetActive(isActive);
        LV.Invalidate();
    }

    public void FocusList() => LV.Focus();
    public void FocusPath() => pathBox.Focus();

    // =====================================================================
    //  Tabs
    // =====================================================================
    public void Init(IList<string> paths, int activeIndex)
    {
        tabList.Clear();
        foreach (var p in paths.Where(p => !string.IsNullOrWhiteSpace(p))) tabList.Add(new TabState { Path = p });
        if (tabList.Count == 0) tabList.Add(new TabState { Path = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) });
        curTab = Math.Clamp(activeIndex, 0, tabList.Count - 1);
        RebuildTabs();
        Navigate(Current.Path, true, null, true);
    }

    void RebuildTabs()
    {
        var t = ThemeManager.Current;
        int px = Icons.Size(this);
        tabBar.SuspendLayout();
        tabBar.Items.Clear();
        for (int i = 0; i < tabList.Count; i++)
        {
            int idx = i;
            var b = new ToolStripButton(Util.TabTitle(tabList[i].Path))
            {
                Checked = i == curTab,
                ToolTipText = tabList[i].Path + "\n(middle-click to close)",
                Margin = new Padding(0, 1, 2, 0),
                Padding = new Padding(8, 1, 8, 2)
            };
            b.MouseUp += (s, e) =>
            {
                if (e.Button == MouseButtons.Left) BeginInvoke(new Action(() => SelectTab(idx)));
                else if (e.Button == MouseButtons.Middle) BeginInvoke(new Action(() => CloseTabAt(idx)));
            };
            tabBar.Items.Add(b);
        }
        var add = new ToolStripButton
        {
            DisplayStyle = ToolStripItemDisplayStyle.Image,
            ToolTipText = Tr("New tab (Ctrl+T)"),
            Tag = new IconSpec(Glyph.Add)
        };
        add.Click += (s, e) => { PanelActivated?.Invoke(this, EventArgs.Empty); BeginInvoke(new Action(NewTab)); };
        tabBar.Items.Add(add);
        ThemeManager.ApplyItems(tabBar.Items, t, px);
        tabBar.ResumeLayout();
    }

    void SelectTab(int i)
    {
        PanelActivated?.Invoke(this, EventArgs.Empty);
        if (i < 0 || i >= tabList.Count) return;
        if (i != curTab)
        {
            curTab = i;
            RebuildTabs();
            Navigate(Current.Path, false, null, true);
        }
        LV.Focus();
    }

    public void NewTab()
    {
        string p = CurrentPath;
        tabList.Insert(curTab + 1, new TabState { Path = p });
        curTab++;
        RebuildTabs();
        Navigate(p, true, null, true);
    }

    public void CloseTab() => CloseTabAt(curTab);

    void CloseTabAt(int i)
    {
        if (tabList.Count <= 1 || i < 0 || i >= tabList.Count) return;
        bool wasSelected = i == curTab;
        tabList.RemoveAt(i);
        if (i < curTab) curTab--;
        else if (wasSelected) curTab = Math.Min(i, tabList.Count - 1);
        RebuildTabs();
        if (wasSelected) Navigate(Current.Path, false, null, true);
    }

    public void NextTab(int dir)
    {
        if (tabList.Count < 2) return;
        SelectTab((curTab + dir + tabList.Count) % tabList.Count);
    }

    // =====================================================================
    //  Drives
    // =====================================================================
    public void RefreshDrives()
    {
        driveBar.SuspendLayout();
        driveBar.Items.Clear();
        foreach (var d in DriveInfo.GetDrives())
        {
            string root = d.Name;
            int icon = IconCache.ForDrive(d);
            var b = new ToolStripButton(root[..1].ToLowerInvariant())
            {
                Tag = root,
                ImageScaling = ToolStripItemImageScaling.None,
                Image = icon >= 0 ? IconCache.List.Images[icon] : null,
                ToolTipText = $"{root}  ({d.DriveType})",
                Margin = new Padding(0, 1, 1, 1)
            };
            b.Click += (s, e) => { PanelActivated?.Invoke(this, EventArgs.Empty); GoDrive(root); LV.Focus(); };
            driveBar.Items.Add(b);
        }
        driveBar.Items.Add(freeLabel);
        driveBar.ResumeLayout();
        UpdateDriveInfo();
    }

    void GoDrive(string root)
    {
        Remote = null;   // a drive button always returns to local folders
        Navigate(lastPathPerDrive.TryGetValue(root, out var p) && Directory.Exists(p) ? p : root);
    }

    async void UpdateDriveInfo()
    {
        string path = CurrentPath;
        if (path == "") return;
        if (Remote != null)
        {
            foreach (ToolStripItem i in driveBar.Items) if (i is ToolStripButton rb) rb.Checked = false;
            if (!IsDisposed) freeLabel.Text = remoteLabel;
            return;
        }
        string root = Path.GetPathRoot(path) ?? "";
        foreach (ToolStripItem i in driveBar.Items)
            if (i is ToolStripButton b) b.Checked = string.Equals((string)b.Tag, root, StringComparison.OrdinalIgnoreCase);
        string txt = await Task.Run(() =>
        {
            try
            {
                var d = new DriveInfo(root);
                string label = string.IsNullOrEmpty(d.VolumeLabel) ? "" : $"[{d.VolumeLabel}]  ";
                return label + Fmt("{0} free of {1}", Util.FormatSize(d.AvailableFreeSpace), Util.FormatSize(d.TotalSize));
            }
            catch { return root; }
        });
        if (!IsDisposed) freeLabel.Text = txt;
    }

    // =====================================================================
    //  Navigation
    // =====================================================================
    public async void Navigate(string path, bool addHistory = true, string focusName = null, bool fallback = false)
    {
        path = Remote != null ? path : Util.NormalizePath(path);
        if (path == null || Current == null) return;
        if (Remote == null && File.Exists(path))
        {
            focusName = Path.GetFileName(path);
            path = Path.GetDirectoryName(path);
        }

        int ver = ++navVersion;
        refreshVersion++;
        navigating = true;
        List<FileItem> result = null;
        string error = null;
        UseWaitCursor = true;
        if (Remote != null) statusLabel.Text = Tr("Loading…");   // a remote listing takes a moment
        try { result = await ListAsync(path); }
        catch (Exception ex) { error = ex.Message; }
        if (ver != navVersion || IsDisposed) return;
        UseWaitCursor = false;
        navigating = false;

        if (error != null)
        {
            if (fallback && Remote == null)
            {
                string p = path;
                while ((p = Path.GetDirectoryName(p)) != null)
                    if (Directory.Exists(p)) { Navigate(p, addHistory, null, false); return; }
                if (!Util.SamePath(path, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)))
                    Navigate(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), addHistory, null, false);
                return;
            }
            MessageBox.Show(FindForm(), Fmt("Cannot open folder:\n{0}\n\n{1}", path, error), "File Commander",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            pathBox.Text = CurrentPath;
            return;
        }

        var tab = Current;
        string old = tab.Path;
        if (focusName == null && !string.IsNullOrEmpty(old))
        {
            string oldParent = Path.GetDirectoryName(old.TrimEnd('\\'));
            if (oldParent != null && Util.SamePath(oldParent, path)) focusName = Path.GetFileName(old.TrimEnd('\\'));
        }
        tab.Path = path;
        if (addHistory && (tab.HistIndex < 0 || !Util.SamePath(tab.History[tab.HistIndex], path)))
        {
            if (tab.HistIndex < tab.History.Count - 1)
                tab.History.RemoveRange(tab.HistIndex + 1, tab.History.Count - tab.HistIndex - 1);
            tab.History.Add(path);
            if (tab.History.Count > 60) tab.History.RemoveAt(0);
            tab.HistIndex = tab.History.Count - 1;
        }
        string root = Path.GetPathRoot(path);
        if (!string.IsNullOrEmpty(root)) lastPathPerDrive[root] = path;

        suppressFilter = true;
        filterBox.Text = "";
        suppressFilter = false;
        filterPanel.Visible = false;

        all = result;
        Rebuild(focusName ?? "..", null);
        pathBox.Text = path;
        if (curTab < tabBar.Items.Count)
        {
            tabBar.Items[curTab].Text = Util.TabTitle(path);
            tabBar.Items[curTab].ToolTipText = path + "\n(middle-click to close)";
        }
        SetupWatcher();
        UpdateDriveInfo();
        PathChanged?.Invoke(this, EventArgs.Empty);
    }

    public async void RefreshList(string focusOverride = null)
    {
        string path = CurrentPath;
        if (path == "" || navigating) return;
        int ver = ++refreshVersion;
        List<FileItem> result;
        try { result = await ListAsync(path); }
        catch
        {
            if (ver == refreshVersion && !navigating) Navigate(path, false, null, true);
            return;
        }
        if (ver != refreshVersion || navigating || IsDisposed || !Util.SamePath(path, CurrentPath)) return;

        // keep marks and calculated folder sizes
        var old = all.Where(x => !x.IsParent).ToDictionary(x => x.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var it in result)
            if (old.TryGetValue(it.Name, out var o))
            {
                it.Mark = o.Mark;
                if (it.IsDir && o.Size >= 0) it.Size = o.Size;
            }

        int focusIdx = Native.GetFocused(LV);
        string focus = focusOverride ?? FocusedItem?.Name;
        var sel = focusOverride != null ? null : SelectedNames();
        int top = items.Count > 0 ? Native.GetTopIndex(LV) : -1;
        all = result;
        Rebuild(focus, sel, focusIdx, top);
    }

    /// <summary>Set while this panel shows a folder on a remote server (SFTP / SCP); null for local folders.</summary>
    public RemoteProfile Remote { get; private set; }
    string remoteLabel = "";

    /// <summary>Shows <paramref name="path"/> on the remote server. The connection must already be tested.</summary>
    public void EnterRemote(RemoteProfile p, string path)
    {
        Remote = p;
        remoteLabel = Fmt("Remote: {0}", (string.IsNullOrWhiteSpace(p.User) ? "" : p.User + "@") + p.Host);
        Navigate(string.IsNullOrWhiteSpace(path) ? "." : path, true, null, false);
    }

    /// <summary>Returns this panel to the local file system (home folder).</summary>
    public void LeaveRemote()
    {
        if (Remote == null) return;
        Remote = null;
        remoteLabel = "";
        Navigate(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), true, null, true);
    }

    Task<List<FileItem>> ListAsync(string path) =>
        Remote != null ? ReadRemote(Remote, path) : Task.Run(() => ReadDir(path));

    static async Task<List<FileItem>> ReadRemote(RemoteProfile p, string path)
    {
        var entries = await RemoteClient.ListAsync(p, path, CancellationToken.None);
        var list = new List<FileItem>();
        if (path != "/")
            list.Add(new FileItem { Name = "..", IsParent = true, IsDir = true, FullPath = RemoteClient.RemoteParent(path) });
        foreach (var e in entries)
        {
            if (!ShowHidden && e.Name.StartsWith('.')) continue;
            list.Add(new FileItem
            {
                Name = e.Name,
                FullPath = RemoteClient.RemoteJoin(path, e.Name),
                IsDir = e.IsDir,
                Size = e.IsDir ? -1 : e.Size,
                Modified = e.Modified
            });
        }
        return list;
    }

    static List<FileItem> ReadDir(string path)
    {
        var di = new DirectoryInfo(path);
        if (!di.Exists) throw new DirectoryNotFoundException(Tr("Folder not found."));
        var list = new List<FileItem>();
        if (di.Parent != null)
            list.Add(new FileItem { Name = "..", IsParent = true, IsDir = true, FullPath = di.Parent.FullName });
        var opts = new EnumerationOptions { IgnoreInaccessible = false, AttributesToSkip = 0 };
        foreach (var f in di.EnumerateFileSystemInfos("*", opts))
        {
            if (!ShowHidden && (f.Attributes & FileAttributes.Hidden) != 0) continue;
            list.Add(FileItem.From(f));
        }
        return list;
    }

    void Rebuild(string focusName, ICollection<string> selectNames, int fallbackIndex = 0, int restoreTop = -1)
    {
        string f = filterBox.Text.Trim();
        IEnumerable<FileItem> src = all;
        if (f.Length > 0)
        {
            bool wild = f.IndexOfAny(new[] { '*', '?' }) >= 0;
            src = all.Where(x => x.IsParent || (wild
                ? System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(f, x.Name, true)
                : x.Name.Contains(f, StringComparison.OrdinalIgnoreCase)));
        }
        hover?.Cancel();
        items = src.ToList();
        items.Sort(SortCompare);

        Native.SetSelected(LV, -1, false);
        LV.VirtualListSize = items.Count;
        if (items.Count == 0) { LV.Invalidate(); UpdateStatus(); return; }

        int fi = -1;
        if (focusName != null) fi = items.FindIndex(x => string.Equals(x.Name, focusName, StringComparison.OrdinalIgnoreCase));
        if (fi < 0) fi = Math.Clamp(fallbackIndex, 0, items.Count - 1);

        bool anySel = false;
        if (selectNames != null && selectNames.Count > 0)
        {
            var set = new HashSet<string>(selectNames, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < items.Count; i++)
                if (set.Contains(items[i].Name)) { Native.SetSelected(LV, i, true); anySel = true; }
        }
        Native.SetFocused(LV, fi);
        if (!anySel) Native.SetSelected(LV, fi, true);

        if (restoreTop >= 0)
        {
            int cur = Native.GetTopIndex(LV);
            if (cur != restoreTop)
            {
                try { Native.ScrollBy(LV, (restoreTop - cur) * LV.GetItemRect(0).Height); } catch { }
            }
        }
        LV.EnsureVisible(fi);
        LV.Invalidate();
        UpdateStatus();
    }

    void SetupWatcher()
    {
        watcher?.Dispose();
        watcher = null;
        if (Remote != null) return;   // no file system watcher for remote folders
        try
        {
            watcher = new FileSystemWatcher(CurrentPath)
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size |
                               NotifyFilters.LastWrite | NotifyFilters.Attributes,
                IncludeSubdirectories = false,
                SynchronizingObject = this
            };
            FileSystemEventHandler h = (s, e) => { if (!refreshTimer.Enabled) refreshTimer.Start(); };
            watcher.Changed += h;
            watcher.Created += h;
            watcher.Deleted += h;
            watcher.Renamed += (s, e) => { if (!refreshTimer.Enabled) refreshTimer.Start(); };
            watcher.EnableRaisingEvents = true;
        }
        catch { watcher = null; }
    }

    public void GoUp()
    {
        if (Remote != null) { Navigate(RemoteClient.RemoteParent(CurrentPath)); return; }
        var parent = Directory.GetParent(CurrentPath.TrimEnd('\\'));
        if (CurrentPath.Length <= 3 || parent == null) return;
        Navigate(parent.FullName);
    }

    public void GoRoot()
    {
        if (Remote != null) { Navigate("/"); return; }
        var root = Path.GetPathRoot(CurrentPath);
        if (!string.IsNullOrEmpty(root)) Navigate(root);
    }

    public void GoBack()
    {
        var t = Current;
        if (t == null || t.HistIndex <= 0) return;
        t.HistIndex--;
        Navigate(t.History[t.HistIndex], false, null, true);
    }

    public void GoForward()
    {
        var t = Current;
        if (t == null || t.HistIndex >= t.History.Count - 1) return;
        t.HistIndex++;
        Navigate(t.History[t.HistIndex], false, null, true);
    }

    public void OpenFocused()
    {
        var it = FocusedItem;
        if (it == null) return;
        if (it.IsParent) GoUp();
        else if (it.IsDir) Navigate(it.FullPath);
        else if (Remote != null)
            MessageBox.Show(FindForm(), Tr("Remote files cannot be opened directly. Select them and press F5 to download first."),
                "File Commander", MessageBoxButtons.OK, MessageBoxIcon.Information);
        else Util.ShellOpen(it.FullPath, CurrentPath, FindForm());
    }

    // =====================================================================
    //  Sorting
    // =====================================================================
    public void SetSort(SortField field, bool toggle)
    {
        if (field == sortField && toggle) sortDesc = !sortDesc;
        else { sortField = field; sortDesc = field == SortField.Date || field == SortField.Size; }
        UpdateHeaders();
        Rebuild(FocusedItem?.Name, SelectedNames());
    }

    void UpdateHeaders()
    {
        for (int i = 0; i < LV.Columns.Count; i++)
            LV.Columns[i].Text = Tr(ColumnNames[i]) + ((int)sortField == i ? (sortDesc ? " ▼" : " ▲") : "");
    }

    int SortCompare(FileItem a, FileItem b)
    {
        if (a.IsParent) return b.IsParent ? 0 : -1;
        if (b.IsParent) return 1;
        if (a.IsDir != b.IsDir) return a.IsDir ? -1 : 1;
        int r = sortField switch
        {
            SortField.Ext => a.IsDir ? 0 : string.Compare(a.Ext, b.Ext, StringComparison.OrdinalIgnoreCase),
            SortField.Size => a.Size.CompareTo(b.Size),
            SortField.Date => a.Modified.CompareTo(b.Modified),
            SortField.Attr => ((int)a.Attr).CompareTo((int)b.Attr),
            _ => 0
        };
        if (r == 0) r = Native.StrCmpLogicalW(a.Name, b.Name);
        return sortDesc ? -r : r;
    }

    // =====================================================================
    //  Rendering
    // =====================================================================
    void LV_RetrieveVirtualItem(object sender, RetrieveVirtualItemEventArgs e)
    {
        if (e.ItemIndex >= items.Count)
        {
            e.Item = new ListViewItem(new[] { "", "", "", "", "" });
            return;
        }
        var it = items[e.ItemIndex];
        var lvi = new ListViewItem(it.IsParent ? ".." : it.IsDir ? it.Name : it.BaseName, TileMode ? TileImage(it) : IconCache.For(it));
        lvi.SubItems.Add(it.IsDir ? "" : it.Ext);
        lvi.SubItems.Add(SizeText(it));
        lvi.SubItems.Add(it.IsParent ? "" : it.Modified.ToString("yyyy-MM-dd HH:mm"));
        lvi.SubItems.Add(it.IsParent ? "" : Util.AttrString(it.Attr));
        if (it.IsDir) lvi.Font = boldFont;
        var t = ThemeManager.Current;
        Color? c = it.Mark switch
        {
            CompareMark.Newer => t.Red,
            CompareMark.Unique => t.Green,
            CompareMark.Different => t.Orange,
            CompareMark.Older => t.GrayText,
            _ => null
        };
        if (c != null) lvi.ForeColor = c.Value;
        else if (!it.IsParent && (it.Attr & (FileAttributes.Hidden | FileAttributes.System)) != 0)
            lvi.ForeColor = t.GrayText;
        else lvi.ForeColor = t.ListFore;
        lvi.BackColor = t.ListBack;
        e.Item = lvi;
    }

    // =====================================================================
    //  Tile view (Kachelansicht) with image previews
    // =====================================================================

    /// <summary>true: tiles with thumbnails; false: details list. Shared by all panels, saved in the settings.</summary>
    public static bool TileMode;

    const int ThumbSize = 96;
    const int MaxTileImages = 800;
    static ImageList tileImages;
    static readonly Dictionary<string, int> tileIndex = new(StringComparer.OrdinalIgnoreCase);
    static readonly HashSet<string> pendingThumbs = new(StringComparer.OrdinalIgnoreCase);
    static readonly List<FilePanel> panels = new();

    static ImageList TileImages => tileImages ??= new ImageList
    {
        ColorDepth = ColorDepth.Depth32Bit,
        ImageSize = new Size(ThumbSize, ThumbSize)
    };

    /// <summary>Switches this panel between the details list and the tile view.</summary>
    public void ApplyView()
    {
        if (!panels.Contains(this)) panels.Add(this);
        // LargeIcon grid: the Tile view is not allowed for virtual lists (the list is virtual for speed)
        LV.LargeImageList = TileImages;
        LV.View = TileMode ? View.LargeIcon : View.Details;
        LV.Invalidate();
    }

    /// <summary>Image for a tile: a thumbnail for local pictures (loaded in the background), otherwise the file's icon.</summary>
    int TileImage(FileItem it)
    {
        if (!it.IsParent && !it.IsDir && Remote == null && ImagePreview.IsImage(it.Name))
        {
            if (tileIndex.TryGetValue(it.FullPath, out int idx)) return idx;
            if (pendingThumbs.Add(it.FullPath)) LoadThumbnail(it.FullPath);
        }
        return TileIcon(it);
    }

    /// <summary>Large shell icon of a file type (cached per type; folders and files with their own icon are cached per path).</summary>
    int TileIcon(FileItem it)
    {
        string key = it.IsParent || it.IsDir ? "<dir>" : "tile-ext:" + it.Ext;
        if (tileIndex.TryGetValue(key, out int idx)) return idx;
        using var icon = LargeIconOf(it);
        if (icon == null) return -1;
        using var big = new Bitmap(ThumbSize, ThumbSize);
        using (var g = Graphics.FromImage(big))
        {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            int px = ThumbSize * 2 / 3;
            g.DrawImage(icon.ToBitmap(), (ThumbSize - px) / 2, (ThumbSize - px) / 2, px, px);
        }
        return AddTileImage(key, big);
    }

    static Icon LargeIconOf(FileItem it)
    {
        bool dir = it.IsParent || it.IsDir;
        var info = new Native.SHFILEINFO();
        uint attr = dir ? Native.FILE_ATTRIBUTE_DIRECTORY : Native.FILE_ATTRIBUTE_NORMAL;
        string probe = dir ? "folder" : "file" + (it.Ext.Length > 0 ? "." + it.Ext : "");
        IntPtr r = Native.SHGetFileInfo(probe, attr, ref info, (uint)System.Runtime.InteropServices.Marshal.SizeOf(info),
            Native.SHGFI_ICON | Native.SHGFI_LARGEICON | Native.SHGFI_USEFILEATTRIBUTES);
        if (r == IntPtr.Zero || info.hIcon == IntPtr.Zero) return null;
        try { return (Icon)Icon.FromHandle(info.hIcon).Clone(); }
        finally { Native.DestroyIcon(info.hIcon); }
    }

    int AddTileImage(string key, Bitmap bmp)
    {
        if (tileImages != null && tileImages.Images.Count >= MaxTileImages)
        {
            tileImages.Images.Clear();   // indices change: forget them all, the visible tiles ask again
            tileIndex.Clear();
            foreach (var p in panels) if (!p.IsDisposed) p.LV.Invalidate();
        }
        TileImages.Images.Add(bmp);
        int idx = TileImages.Images.Count - 1;
        tileIndex[key] = idx;
        return idx;
    }

    async void LoadThumbnail(string path)
    {
        Bitmap bmp = null;
        try { bmp = await ImagePreview.ThumbnailAsync(path, ThumbSize); }
        catch { }
        pendingThumbs.Remove(path);
        if (bmp == null) return;
        using (bmp) AddTileImage(path, bmp);
        foreach (var p in panels)
            if (!p.IsDisposed && TileMode && p.LV.Visible) p.LV.Invalidate();
    }

    static string SizeText(FileItem it) =>
        it.IsParent ? "" :
        it.IsDir ? (it.Size == -2 ? "…" : it.Size >= 0 ? Util.FormatSize(it.Size) : "<DIR>") :
        Util.FormatSize(it.Size);

    void QueueStatus()
    {
        if (statusPending || !IsHandleCreated) return;
        statusPending = true;
        BeginInvoke(new Action(() => { statusPending = false; UpdateStatus(); }));
    }

    void UpdateStatus()
    {
        int files = 0, dirs = 0, sFiles = 0, sDirs = 0;
        long total = 0, sel = 0;
        foreach (var it in items)
        {
            if (it.IsParent) continue;
            if (it.IsDir) { dirs++; if (it.Size > 0) total += it.Size; }
            else { files++; total += it.Size; }
        }
        foreach (int i in LV.SelectedIndices)
        {
            if (i >= items.Count) continue;
            var it = items[i];
            if (it.IsParent) continue;
            if (it.IsDir) { sDirs++; if (it.Size > 0) sel += it.Size; }
            else { sFiles++; sel += it.Size; }
        }
        statusLabel.Text = Fmt("{0} / {1} in {2} / {3} files, {4} / {5} folders",
                               Util.FormatSize(sel), Util.FormatSize(total), sFiles.ToString("N0"), files.ToString("N0"),
                               sDirs.ToString("N0"), dirs.ToString("N0")) + (filterBox.Text.Length > 0 ? Tr("   [filtered]") : "");
    }

    // =====================================================================
    //  Selection
    // =====================================================================
    void MoveCursor(int idx)
    {
        if (idx < 0 || idx >= items.Count) return;
        Native.SetSelected(LV, -1, false);
        Native.SetFocused(LV, idx);
        Native.SetSelected(LV, idx, true);
        LV.EnsureVisible(idx);
    }

    public void FocusName(string name)
    {
        int i = items.FindIndex(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
        if (i >= 0) MoveCursor(i);
    }

    void ToggleFocused(bool moveDown)
    {
        int i = Native.GetFocused(LV);
        if (i < 0 || i >= items.Count) return;
        if (!items[i].IsParent) Native.SetSelected(LV, i, !Native.IsSelected(LV, i));
        if (moveDown && i < items.Count - 1)
        {
            Native.SetFocused(LV, i + 1);
            LV.EnsureVisible(i + 1);
        }
        QueueStatus();
    }

    public void SelectAll()
    {
        Native.SetSelected(LV, -1, true);
        if (items.Count > 0 && items[0].IsParent) Native.SetSelected(LV, 0, false);
        QueueStatus();
    }

    public void DeselectAll()
    {
        Native.SetSelected(LV, -1, false);
        QueueStatus();
    }

    public void InvertSelection()
    {
        var sel = new HashSet<int>(LV.SelectedIndices.Cast<int>());
        for (int i = 0; i < items.Count; i++)
            Native.SetSelected(LV, i, !items[i].IsParent && !sel.Contains(i));
        QueueStatus();
    }

    public void SelectGroup(bool select)
    {
        var m = InputDialog.Show(FindForm(), select ? Tr("Select group") : Tr("Deselect group"),
            Tr("File mask  (e.g.  *.txt;*.log   exclude with  !*.bak):"), lastMask);
        if (m == null) return;
        lastMask = m;
        for (int i = 0; i < items.Count; i++)
            if (!items[i].IsParent && Util.MatchMask(items[i].Name, m)) Native.SetSelected(LV, i, select);
        QueueStatus();
    }

    public void SelectSameExt()
    {
        var f = FocusedItem;
        if (f == null || f.IsDir) return;
        for (int i = 0; i < items.Count; i++)
            if (!items[i].IsDir && string.Equals(items[i].Ext, f.Ext, StringComparison.OrdinalIgnoreCase))
                Native.SetSelected(LV, i, true);
        QueueStatus();
    }

    public void SetMarks(Dictionary<string, CompareMark> marks)
    {
        foreach (var it in all) it.Mark = marks.TryGetValue(it.Name, out var m) ? m : CompareMark.None;
        Native.SetSelected(LV, -1, false);
        for (int i = 0; i < items.Count; i++)
            if (items[i].Mark is CompareMark.Newer or CompareMark.Unique) Native.SetSelected(LV, i, true);
        LV.Invalidate();
        UpdateStatus();
    }

    // =====================================================================
    //  Filter & folder sizes
    // =====================================================================
    public void ShowFilter()
    {
        filterPanel.Visible = true;
        filterBox.Focus();
        filterBox.SelectAll();
    }

    void HideFilter()
    {
        suppressFilter = true;
        filterBox.Text = "";
        suppressFilter = false;
        filterPanel.Visible = false;
        Rebuild(FocusedItem?.Name, SelectedNames());
        LV.Focus();
    }

    public async void CalcSize(FileItem it)
    {
        if (Remote != null) return;   // folder sizes are only calculated for local folders
        if (!it.IsDir || it.IsParent || it.Size == -2) return;
        it.Size = -2;
        LV.Invalidate();
        string p = it.FullPath;
        it.Size = await Task.Run(() => Util.DirSize(p));
        LV.Invalidate();
        QueueStatus();
    }

    public async void CalcAllSizes()
    {
        if (Remote != null) return;
        var dirs = items.Where(x => x.IsDir && !x.IsParent).ToList();
        foreach (var d in dirs) d.Size = -2;
        LV.Invalidate();
        foreach (var d in dirs)
        {
            string p = d.FullPath;
            d.Size = await Task.Run(() => Util.DirSize(p));
            if (IsDisposed) return;
            LV.Invalidate();
        }
        UpdateStatus();
    }

    // =====================================================================
    //  Keyboard
    // =====================================================================
    void LV_KeyDown(object sender, KeyEventArgs e)
    {
        switch (e.KeyData)
        {
            case Keys.Enter: OpenFocused(); break;
            case Keys.Control | Keys.Enter:
                {
                    var f = FocusedItem;
                    if (f != null) InsertToCommandLine?.Invoke(Util.Quote(f.IsParent ? ".." : f.Name));
                    break;
                }
            case Keys.Back:
            case Keys.Control | Keys.PageUp: GoUp(); break;
            case Keys.Control | Keys.PageDown:
                if (FocusedItem is { IsDir: true }) OpenFocused();
                break;
            case Keys.Insert: ToggleFocused(true); break;
            case Keys.Space:
                {
                    ToggleFocused(false);
                    var f = FocusedItem;
                    if (f is { IsDir: true, IsParent: false } && Native.IsSelected(LV, Native.GetFocused(LV))) CalcSize(f);
                    break;
                }
            case Keys.Add: SelectGroup(true); break;
            case Keys.Subtract: SelectGroup(false); break;
            case Keys.Multiply: InvertSelection(); break;
            case Keys.Control | Keys.A: SelectAll(); break;
            case Keys.Control | Keys.F: ShowFilter(); break;
            case Keys.Escape:
                if (filterPanel.Visible) HideFilter(); else return;
                break;
            case Keys.Home: MoveCursor(0); break;
            case Keys.End: MoveCursor(items.Count - 1); break;
            default: return;
        }
        e.Handled = true;
        e.SuppressKeyPress = true;
    }

    void LV_KeyPress(object sender, KeyPressEventArgs e)
    {
        if (char.IsControl(e.KeyChar) || e.KeyChar == ' ') return;
        var now = DateTime.Now;
        if ((now - lastTypeTime).TotalMilliseconds > 900) typeAhead = "";
        lastTypeTime = now;
        typeAhead += e.KeyChar;
        e.Handled = true;
        if (items.Count == 0) return;

        int start = Math.Max(0, Native.GetFocused(LV));
        if (typeAhead.Length == 1) start++;           // single key: cycle to next match
        for (int n = 0; n < items.Count; n++)
        {
            int i = (start + n) % items.Count;
            if (!items[i].IsParent && items[i].Name.StartsWith(typeAhead, StringComparison.OrdinalIgnoreCase))
            {
                MoveCursor(i);
                return;
            }
        }
    }

    // =====================================================================
    //  Drag & drop
    // =====================================================================
    /// <summary>Items dragged from a remote panel, valid only while that drag runs.</summary>
    static (RemoteProfile Profile, List<(string Remote, bool IsDir, string Name)> Items)? remoteDrag;
    const string RemoteDragFormat = "FileCommander.RemoteItems";

    /// <summary>Remote items were dropped on this local panel: download them into the panel's folder.</summary>
    public event Action<RemoteProfile, List<(string Remote, bool IsDir, string Name)>, string> RemoteDownloadRequested;

    void LV_ItemDrag(object sender, ItemDragEventArgs e)
    {
        var sel = GetSelected();
        if (sel.Count == 0) return;
        if (Remote != null)
        {
            // remote items: dropping on a local panel downloads them (see LV_DragDrop)
            remoteDrag = (Remote, sel.Select(x => (x.FullPath, x.IsDir, x.Name)).ToList());
            try { LV.DoDragDrop(new DataObject(RemoteDragFormat, "remote"), DragDropEffects.Copy); }
            finally { remoteDrag = null; }
            return;
        }
        var data = new DataObject(DataFormats.FileDrop, sel.Select(x => x.FullPath).ToArray());
        LV.DoDragDrop(data, DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link);
    }

    string DropTarget(int x, int y, string[] files)
    {
        var hit = LV.HitTest(LV.PointToClient(new Point(x, y))).Item;
        if (hit != null && hit.Index < items.Count)
        {
            var it = items[hit.Index];
            if (it.IsDir && !files.Any(f => Util.SamePath(f, it.FullPath))) return it.FullPath;
        }
        return CurrentPath;
    }

    void LV_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data != null && e.Data.GetDataPresent(RemoteDragFormat))
        {
            e.Effect = remoteDrag != null && Remote == null ? DragDropEffects.Copy : DragDropEffects.None;
            return;
        }
        if (e.Data?.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0)
        {
            e.Effect = DragDropEffects.None;
            return;
        }
        string target = DropTarget(e.X, e.Y, files);
        if (files.All(f => Util.SamePath(Path.GetDirectoryName(f) ?? "", target)))
        {
            e.Effect = DragDropEffects.None;
            return;
        }
        bool shift = (e.KeyState & 4) != 0;
        if (shift && (e.AllowedEffect & DragDropEffects.Move) != 0) e.Effect = DragDropEffects.Move;
        else if ((e.AllowedEffect & DragDropEffects.Copy) != 0) e.Effect = DragDropEffects.Copy;
        else e.Effect = e.AllowedEffect & DragDropEffects.Move;
    }

    void LV_DragDrop(object sender, DragEventArgs e)
    {
        if (e.Data != null && e.Data.GetDataPresent(RemoteDragFormat))
        {
            var src = remoteDrag;
            if (src != null && Remote == null && e.Effect != DragDropEffects.None)
                RemoteDownloadRequested?.Invoke(src.Value.Profile, src.Value.Items, CurrentPath);
            return;
        }
        if (e.Data?.GetData(DataFormats.FileDrop) is not string[] files || e.Effect == DragDropEffects.None) return;
        string target = DropTarget(e.X, e.Y, files);
        FilesDropped?.Invoke(files, target, e.Effect == DragDropEffects.Move);
    }
}
