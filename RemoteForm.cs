namespace FileCommander;

/// <summary>
/// Remote storage window (SFTP / SCP): connect, browse a server folder, download to the local panel
/// folder, upload the local selection, create, rename and delete remote items.
/// </summary>
public class RemoteForm : Form
{
    readonly AppSettings settings;
    readonly string localDir;
    readonly List<string> localSelection;
    readonly Action localChanged;

    readonly ComboBox cProto;
    readonly TextBox tHost, tUser, tKey, tPath;
    readonly NumericUpDown nPort;
    readonly ListView lv;
    readonly Label status;
    readonly Button bConnect, bKey, bUp, bRefresh, bDown, bUpload, bMkdir, bRename, bDelete, bStop;
    readonly List<RemoteEntry> items = new();
    CancellationTokenSource cts;
    bool connected;

    public RemoteForm(AppSettings settings, string localDir, List<string> localSelection, Action localChanged)
    {
        this.settings = settings;
        this.localDir = localDir;
        this.localSelection = localSelection;
        this.localChanged = localChanged;

        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = ThemeManager.UiFont;
        Text = Tr("Remote connection (SFTP / SCP)");
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(900, 560);
        MinimumSize = new Size(640, 420);
        ShowInTaskbar = false;
        ShowIcon = false;

        // ---- connection bar
        var conn = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, ColumnCount = 8, RowCount = 2,
            Padding = new Padding(8, 8, 8, 0)
        };
        for (int i = 0; i < 8; i++) conn.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        conn.ColumnStyles[3] = new ColumnStyle(SizeType.Percent, 100);

        var prof = settings.Remote ?? new RemoteProfile();
        cProto = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 90 };
        cProto.Items.AddRange(new object[] { "SFTP", "SCP" });
        cProto.SelectedIndex = prof.IsScp ? 1 : 0;
        tHost = new TextBox { Text = prof.Host, Dock = DockStyle.Fill };
        nPort = new NumericUpDown { Minimum = 1, Maximum = 65535, Value = Math.Clamp(prof.Port, 1, 65535), Width = 80 };
        tUser = new TextBox { Text = prof.User, Width = 140 };
        tKey = new TextBox { Text = prof.KeyFile, Width = 240 };
        bKey = new Button { Text = "…", AutoSize = true, MinimumSize = new Size(32, 26) };
        bConnect = new Button { Text = Tr("Connect"), AutoSize = true, MinimumSize = new Size(100, 28) };
        bKey.Click += (s, e) => BrowseKey();
        bConnect.Click += (s, e) => Connect();
        tHost.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Connect(); } };

        conn.Controls.Add(new Label { Text = Tr("Protocol"), AutoSize = true, Margin = new Padding(3, 7, 3, 3) }, 0, 0);
        conn.Controls.Add(cProto, 1, 0);
        conn.Controls.Add(new Label { Text = Tr("Host"), AutoSize = true, Margin = new Padding(12, 7, 3, 3) }, 2, 0);
        conn.Controls.Add(tHost, 3, 0);
        conn.Controls.Add(new Label { Text = Tr("Port"), AutoSize = true, Margin = new Padding(12, 7, 3, 3) }, 4, 0);
        conn.Controls.Add(nPort, 5, 0);
        conn.Controls.Add(bConnect, 6, 0);
        conn.Controls.Add(new Label { Text = "", AutoSize = true }, 7, 0);
        conn.Controls.Add(new Label { Text = Tr("User"), AutoSize = true, Margin = new Padding(3, 7, 3, 3) }, 0, 1);
        conn.Controls.Add(tUser, 1, 1);
        conn.Controls.Add(new Label { Text = Tr("Key file"), AutoSize = true, Margin = new Padding(12, 7, 3, 3) }, 2, 1);
        conn.Controls.Add(tKey, 3, 1);
        conn.Controls.Add(bKey, 4, 1);

        // ---- path row
        var pathRow = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3, RowCount = 1, Padding = new Padding(8, 6, 8, 0) };
        pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bUp = new Button { Text = "↑", AutoSize = true, MinimumSize = new Size(36, 26) };
        tPath = new TextBox { Text = prof.RemotePath, Dock = DockStyle.Fill, Margin = new Padding(4, 2, 4, 2) };
        bRefresh = new Button { Text = Tr("Refresh"), AutoSize = true, MinimumSize = new Size(90, 26) };
        bUp.Click += (s, e) => GoTo(RemoteClient.RemoteParent(tPath.Text));
        bRefresh.Click += (s, e) => GoTo(tPath.Text);
        tPath.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; GoTo(tPath.Text); } };
        pathRow.Controls.Add(bUp, 0, 0);
        pathRow.Controls.Add(tPath, 1, 0);
        pathRow.Controls.Add(bRefresh, 2, 0);

        // ---- remote file list
        lv = new ListView
        {
            Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = true,
            HideSelection = false, BorderStyle = BorderStyle.None
        };
        typeof(Control).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.SetValue(lv, true);
        lv.Columns.Add(Tr("Name"), LogicalToDeviceUnits(360));
        lv.Columns.Add(Tr("Size"), LogicalToDeviceUnits(110), HorizontalAlignment.Right);
        lv.Columns.Add(Tr("Modified"), LogicalToDeviceUnits(150));
        lv.DoubleClick += (s, e) => OpenSelected();
        lv.SelectedIndexChanged += (s, e) => SetBusy(cts != null);
        lv.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; OpenSelected(); } };

        // ---- bottom: notes, status, buttons
        var note = new Label
        {
            Text = Tr("Uses the OpenSSH client of Windows (sftp, scp). Only key-file or ssh-agent logins are supported. Existing local files with the same name are overwritten on download."),
            Dock = DockStyle.Top, Padding = new Padding(8, 6, 8, 0), Tag = "dim"
        };
        status = new Label { Dock = DockStyle.Bottom, Height = 24, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(8, 0, 0, 0), AutoEllipsis = true };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(6, 4, 6, 6) };
        bDown = Btn(Tr("Download"), (s, e) => Download());
        bUpload = Btn(Tr("Upload"), (s, e) => Upload());
        bMkdir = Btn(Tr("New folder"), (s, e) => Mkdir());
        bRename = Btn(Tr("Rename"), (s, e) => Rename());
        bDelete = Btn(Tr("Delete"), (s, e) => Delete());
        bStop = Btn(Tr("Stop"), (s, e) => cts?.Cancel());
        var bClose = Btn(Tr("Close"), (s, e) => Close());
        buttons.Controls.AddRange(new Control[] { bDown, bUpload, bMkdir, bRename, bDelete, bStop, bClose });
        CancelButton = bClose;

        Controls.Add(lv);
        Controls.Add(pathRow);
        Controls.Add(note);
        Controls.Add(conn);
        Controls.Add(status);
        Controls.Add(buttons);
        ResumeLayout(false);
        PerformLayout();
        ThemeManager.Apply(this);

        SetBusy(false);
        Shown += (s, e) => { if (tHost.Text.Length > 0) Connect(); else tHost.Focus(); };
        FormClosing += (s, e) => cts?.Cancel();
    }

    Button Btn(string text, EventHandler click)
    {
        var b = new Button { Text = text, AutoSize = true, MinimumSize = new Size(96, 28) };
        b.Click += click;
        return b;
    }

    RemoteProfile Profile()
    {
        return new RemoteProfile
        {
            Protocol = cProto.SelectedItem?.ToString() ?? "SFTP",
            Host = tHost.Text.Trim(),
            Port = (int)nPort.Value,
            User = tUser.Text.Trim(),
            KeyFile = tKey.Text.Trim(),
            RemotePath = tPath.Text.Trim().Length > 0 ? tPath.Text.Trim() : "."
        };
    }

    void BrowseKey()
    {
        using var d = new OpenFileDialog { Title = Tr("Select key file"), CheckFileExists = true };
        if (d.ShowDialog(this) == DialogResult.OK) tKey.Text = d.FileName;
    }

    void SetBusy(bool busy)
    {
        bool idle = !busy;
        bool ready = idle && connected;
        int selected = lv.SelectedIndices.Count;
        bStop.Enabled = busy;
        bConnect.Enabled = bKey.Enabled = idle;
        bUp.Enabled = bRefresh.Enabled = bUpload.Enabled = bMkdir.Enabled = ready;
        bDown.Enabled = bDelete.Enabled = ready && selected > 0;
        bRename.Enabled = ready && selected == 1;
        Cursor = busy ? Cursors.WaitCursor : Cursors.Default;
    }

    /// <summary>Runs one remote operation in the background, showing a status text and the Stop button.</summary>
    async Task RunAsync(string text, Func<CancellationToken, Task> work)
    {
        if (cts != null) return;   // one operation at a time
        cts = new CancellationTokenSource();
        status.Text = text;
        SetBusy(true);
        try
        {
            await work(cts.Token);
        }
        catch (OperationCanceledException) { status.Text = Tr("Stopped."); return; }
        catch (RemoteException ex) { MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); status.Text = ex.Message; return; }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); status.Text = ex.Message; return; }
        finally
        {
            cts.Dispose();
            cts = null;
            SetBusy(false);
        }
    }

    async void Connect()
    {
        var p = Profile();
        if (p.Host.Length == 0) { status.Text = Tr("Enter a host name."); tHost.Focus(); return; }
        settings.Remote = p;
        settings.Save();
        connected = false;
        await RunAsync(Tr("Connecting…"), async ct =>
        {
            var list = await RemoteClient.ListAsync(p, p.RemotePath, ct);
            connected = true;
            ShowListing(p.RemotePath, list);
            status.Text = Fmt("Connected to {0}", p.Host);
        });
    }

    async void GoTo(string path)
    {
        if (!connected) return;
        var p = Profile();
        string target = string.IsNullOrWhiteSpace(path) ? "." : path.Trim();
        await RunAsync(Tr("Working…"), async ct =>
        {
            var list = await RemoteClient.ListAsync(p, target, ct);
            ShowListing(target, list);
        });
    }

    void ShowListing(string path, List<RemoteEntry> list)
    {
        tPath.Text = path;
        items.Clear();
        items.AddRange(list);
        lv.BeginUpdate();
        lv.Items.Clear();
        foreach (var it in items)
        {
            var row = new ListViewItem(it.IsDir ? it.Name : it.Name + (it.IsLink ? "  →" : ""))
            {
                Tag = it, ForeColor = it.IsDir ? ThemeManager.Current.Blue : ThemeManager.Current.ListFore
            };
            row.SubItems.Add(it.IsDir ? "<DIR>" : Util.FormatSize(it.Size));
            row.SubItems.Add(it.Modified == default ? "" : it.Modified.ToString("yyyy-MM-dd HH:mm"));
            lv.Items.Add(row);
        }
        lv.EndUpdate();
        status.Text = Fmt("{0} items", items.Count);
        SetBusy(false);
    }

    List<RemoteEntry> Selected() => lv.SelectedItems.Cast<ListViewItem>().Select(x => (RemoteEntry)x.Tag).ToList();

    void OpenSelected()
    {
        var sel = Selected();
        if (sel.Count != 1 || !sel[0].IsDir) return;
        GoTo(RemoteClient.RemoteJoin(tPath.Text, sel[0].Name));
    }

    async void Download()
    {
        var sel = Selected();
        if (sel.Count == 0) { status.Text = Tr("Select one or more files or folders."); return; }
        var p = Profile();
        string dir = tPath.Text;
        var chosen = sel.Select(e => (Remote: RemoteClient.RemoteJoin(dir, e.Name), e.IsDir, e.Name)).ToList();
        await RunAsync(Tr("Downloading…"), async ct =>
        {
            await RemoteClient.DownloadAsync(p, chosen, localDir, ct);
            localChanged?.Invoke();
            status.Text = Tr("Download finished.");
        });
    }

    async void Upload()
    {
        if (localSelection == null || localSelection.Count == 0) { status.Text = Tr("Select one or more local files or folders first."); return; }
        var p = Profile();
        string dir = tPath.Text;
        await RunAsync(Tr("Uploading…"), async ct =>
        {
            await RemoteClient.UploadAsync(p, localSelection, dir, ct);
            status.Text = Tr("Upload finished.");
        });
        if (connected) GoTo(dir);
    }

    async void Mkdir()
    {
        string name = InputDialog.Show(this, Tr("New folder"), Tr("Folder name:"), "New Folder");
        if (string.IsNullOrWhiteSpace(name)) return;
        var p = Profile();
        string path = RemoteClient.RemoteJoin(tPath.Text, name.Trim());
        await RunAsync(Tr("Working…"), ct => RemoteClient.MkdirAsync(p, path, ct));
        if (connected) GoTo(tPath.Text);
    }

    async void Rename()
    {
        var sel = Selected();
        if (sel.Count != 1) return;
        string nn = InputDialog.Show(this, Tr("Rename"), Fmt("Rename \"{0}\" to:", sel[0].Name), sel[0].Name, !sel[0].IsDir);
        if (string.IsNullOrWhiteSpace(nn) || nn == sel[0].Name) return;
        var p = Profile();
        string from = RemoteClient.RemoteJoin(tPath.Text, sel[0].Name);
        string to = RemoteClient.RemoteJoin(tPath.Text, nn.Trim());
        await RunAsync(Tr("Working…"), ct => RemoteClient.RenameAsync(p, from, to, ct));
        if (connected) GoTo(tPath.Text);
    }

    async void Delete()
    {
        var sel = Selected();
        if (sel.Count == 0) return;
        string what = sel.Count == 1 ? "\"" + sel[0].Name + "\"" : Fmt("{0} items", sel.Count);
        if (MessageBox.Show(this, Fmt("Delete {0} on the server?", what), Tr("Delete"),
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        var p = Profile();
        var paths = sel.Select(e => (Path: RemoteClient.RemoteJoin(tPath.Text, e.Name), e.IsDir)).ToList();
        await RunAsync(Tr("Working…"), async ct =>
        {
            foreach (var it in paths) await RemoteClient.DeleteAsync(p, it.Path, it.IsDir, ct);
        });
        if (connected) GoTo(tPath.Text);
    }
}
