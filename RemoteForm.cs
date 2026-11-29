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
    readonly CheckBox chkPw;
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
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        ShowIcon = false;
        ClientSize = new Size(760, 400);

        var prof = settings.Remote ?? new RemoteProfile();

        cProto = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 100 };
        cProto.Items.AddRange(new object[] { "SFTP", "SCP" });
        cProto.SelectedIndex = prof.IsScp ? 1 : 0;
        tHost = new TextBox { Text = prof.Host, Width = 260 };
        nPort = new NumericUpDown { Minimum = 1, Maximum = 65535, Value = Math.Clamp(prof.Port, 1, 65535), Width = 80 };
        tUser = new TextBox { Text = prof.User, Width = 260 };
        tKey = new TextBox { Text = prof.KeyFile, Width = 260 };
        tPath = new TextBox { Text = prof.RemotePath, Width = 260 };
        chkPw = new CheckBox { Text = Tr("Ask for password (not saved)"), Checked = prof.PasswordLogin, AutoSize = true };
        bKey = new Button { Text = "…", AutoSize = true, MinimumSize = new Size(32, 26) };
        bKey.Click += (s, e) => BrowseKey();
        tHost.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Connect(); } };

        // one grid for the whole dialog: label | field | label | field | extra
        var grid = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 5,
            Padding = new Padding(14, 12, 14, 0),
            Dock = DockStyle.Top
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        AddRow(grid, Tr("Protocol"), cProto);
        AddRow(grid, Tr("Host"), tHost, Tr("Port"), nPort);
        AddRow(grid, Tr("User"), tUser);
        AddRow(grid, Tr("Key file"), tKey, null, bKey);
        AddRow(grid, Tr("Login"), chkPw);
        AddRow(grid, Tr("Start folder on the server:"), tPath);

        var note = new Label
        {
            Text = Tr("Uses the OpenSSH client of Windows (sftp, scp). Only key-file or ssh-agent logins are supported. Unknown host keys are refused until the host has been connected once with ssh."),
            AutoSize = true, MaximumSize = new Size(560, 0), Dock = DockStyle.Top,
            Padding = new Padding(14, 10, 14, 0), Tag = "dim"
        };
        status = new Label { Dock = DockStyle.Top, AutoSize = true, MaximumSize = new Size(560, 0), Padding = new Padding(14, 8, 14, 0) };

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(10, 10, 14, 12)
        };
        bClose = new Button { Text = Tr("Close"), DialogResult = DialogResult.Cancel, AutoSize = true, MinimumSize = new Size(96, 28) };
        bConnect = new Button { Text = Tr("Connect"), AutoSize = true, MinimumSize = new Size(110, 28) };
        bConnect.Click += (s, e) => Connect();
        buttons.Controls.Add(bClose);
        buttons.Controls.Add(bConnect);
        CancelButton = bClose;

        // Dock.Top: the control added last sits at the top, so add from the bottom up
        Controls.Add(buttons);
        Controls.Add(status);
        Controls.Add(note);
        Controls.Add(grid);
        ResumeLayout(false);
        PerformLayout();
        ThemeManager.Apply(this);
        FormClosing += (s, e) => cts?.Cancel();
    }

    /// <summary>Adds one row: label, field, optional second label and field, optional extra control.</summary>
    static void AddRow(TableLayoutPanel grid, string label, Control field, string label2 = null, Control field2 = null)
    {
        int row = grid.RowCount++;
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 8, 10, 4) }, 0, row);
        grid.Controls.Add(field, 1, row);
        if (label2 != null)
            grid.Controls.Add(new Label { Text = label2, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(16, 8, 10, 4) }, 2, row);
        if (field2 != null) grid.Controls.Add(field2, 3, row);
    }

    RemoteProfile Profile() => new()
    {
        Protocol = cProto.SelectedItem?.ToString() ?? "SFTP",
        Host = tHost.Text.Trim(),
        Port = (int)nPort.Value,
        User = tUser.Text.Trim(),
        KeyFile = tKey.Text.Trim(),
        RemotePath = tPath.Text.Trim().Length > 0 ? tPath.Text.Trim() : ".",
        PasswordLogin = chkPw.Checked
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
        if (p.PasswordLogin)
        {
            // asked once per connection; the password is only kept in memory while the panel is connected
            string pw = PasswordDialog.Show(this, Text, Tr("Password for the server (kept only while connected):"), false);
            if (string.IsNullOrEmpty(pw)) return;
            p.Password = pw;
        }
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
