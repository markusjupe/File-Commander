namespace FileCommander;

/// <summary>
/// Connection dialog for SFTP / SCP. It tests the connection by listing the start folder.
/// On success the window closes and the connection opens in the other file panel (see MainForm).
/// </summary>
public class RemoteForm : Form
{
    readonly AppSettings settings;
    readonly ComboBox cProto;
    readonly TextBox tHost, tUser, tKey, tPath;
    readonly NumericUpDown nPort;
    readonly Label status;
    readonly Button bConnect, bKey, bClose;
    CancellationTokenSource cts;

    /// <summary>Set when the connection test succeeded.</summary>
    public RemoteProfile Result { get; private set; }

    public RemoteForm(AppSettings settings)
    {
        this.settings = settings;

        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = ThemeManager.UiFont;
        Text = Tr("Remote connection (SFTP / SCP)");
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(640, 260);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        ShowIcon = false;

        var prof = settings.Remote ?? new RemoteProfile();
        var grid = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 4, RowCount = 4, Padding = new Padding(12, 12, 12, 0) };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        cProto = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 90 };
        cProto.Items.AddRange(new object[] { "SFTP", "SCP" });
        cProto.SelectedIndex = prof.IsScp ? 1 : 0;
        tHost = new TextBox { Text = prof.Host, Dock = DockStyle.Fill };
        nPort = new NumericUpDown { Minimum = 1, Maximum = 65535, Value = Math.Clamp(prof.Port, 1, 65535), Width = 80 };
        tUser = new TextBox { Text = prof.User, Dock = DockStyle.Fill };
        tKey = new TextBox { Text = prof.KeyFile, Dock = DockStyle.Fill };
        tPath = new TextBox { Text = prof.RemotePath, Dock = DockStyle.Fill };
        bKey = new Button { Text = "…", AutoSize = true, MinimumSize = new Size(32, 26) };
        bKey.Click += (s, e) => BrowseKey();
        tHost.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Connect(); } };

        AddRow(grid, 0, Tr("Protocol"), cProto, null, null);
        AddRow(grid, 1, Tr("Host"), tHost, Tr("Port"), nPort);
        AddRow(grid, 2, Tr("User"), tUser, null, null);
        AddRow(grid, 3, Tr("Key file"), tKey, null, bKey);

        var pathRow = new Label { Text = Tr("Start folder on the server:"), Dock = DockStyle.Top, Padding = new Padding(12, 10, 12, 0), AutoSize = true };
        var pathBox = new Panel { Dock = DockStyle.Top, Height = 34, Padding = new Padding(12, 4, 12, 0) };
        tPath.Dock = DockStyle.Fill;
        pathBox.Controls.Add(tPath);

        status = new Label { Dock = DockStyle.Bottom, Height = 26, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(12, 0, 0, 0), AutoEllipsis = true };
        var note = new Label
        {
            Text = Tr("Uses the OpenSSH client of Windows (sftp, scp). Only key-file or ssh-agent logins are supported. Unknown host keys are refused until the host has been connected once with ssh."),
            Dock = DockStyle.Bottom, Height = 46, Padding = new Padding(12, 4, 12, 0), Tag = "dim"
        };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(6, 4, 12, 6) };
        bClose = new Button { Text = Tr("Close"), DialogResult = DialogResult.Cancel, AutoSize = true, MinimumSize = new Size(96, 28) };
        bConnect = new Button { Text = Tr("Connect"), AutoSize = true, MinimumSize = new Size(110, 28) };
        bConnect.Click += (s, e) => Connect();
        buttons.Controls.Add(bClose);
        buttons.Controls.Add(bConnect);
        CancelButton = bClose;

        Controls.Add(pathBox);
        Controls.Add(pathRow);
        Controls.Add(grid);
        Controls.Add(status);
        Controls.Add(note);
        Controls.Add(buttons);
        ResumeLayout(false);
        PerformLayout();
        ThemeManager.Apply(this);
        FormClosing += (s, e) => cts?.Cancel();
    }

    static void AddRow(TableLayoutPanel grid, int row, string label, Control a, string label2, Control b)
    {
        grid.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 7, 8, 3) }, 0, row);
        grid.Controls.Add(a, 1, row);
        if (label2 != null) grid.Controls.Add(new Label { Text = label2, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(12, 7, 8, 3) }, 2, row);
        if (b != null) grid.Controls.Add(b, 3, row);
    }

    RemoteProfile Profile() => new()
    {
        Protocol = cProto.SelectedItem?.ToString() ?? "SFTP",
        Host = tHost.Text.Trim(),
        Port = (int)nPort.Value,
        User = tUser.Text.Trim(),
        KeyFile = tKey.Text.Trim(),
        RemotePath = tPath.Text.Trim().Length > 0 ? tPath.Text.Trim() : "."
    };

    void BrowseKey()
    {
        using var d = new OpenFileDialog { Title = Tr("Select key file"), CheckFileExists = true };
        if (d.ShowDialog(this) == DialogResult.OK) tKey.Text = d.FileName;
    }

    async void Connect()
    {
        var p = Profile();
        if (p.Host.Length == 0) { status.Text = Tr("Enter a host name."); tHost.Focus(); return; }
        if (cts != null) return;
        cts = new CancellationTokenSource();
        status.Text = Tr("Connecting…");
        bConnect.Enabled = false;
        Cursor = Cursors.WaitCursor;
        try
        {
            await RemoteClient.ListAsync(p, p.RemotePath, cts.Token);
            settings.Remote = p;
            settings.Save();
            Result = p;
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (OperationCanceledException) { status.Text = Tr("Stopped."); }
        catch (Exception ex) { status.Text = ex.Message; }
        finally
        {
            cts?.Dispose();
            cts = null;
            bConnect.Enabled = true;
            Cursor = Cursors.Default;
        }
    }
}
