namespace FileCommander;

/// <summary>Asks for a password (twice when setting one). Returns null if cancelled.</summary>
static class PasswordDialog
{
    public static string Show(IWin32Window owner, string title, string prompt, bool confirm)
    {
        using var f = new Form();
        f.SuspendLayout();
        f.AutoScaleDimensions = new SizeF(96F, 96F);
        f.AutoScaleMode = AutoScaleMode.Dpi;
        f.Font = ThemeManager.UiFont;
        f.Text = title;
        f.FormBorderStyle = FormBorderStyle.FixedDialog;
        f.MaximizeBox = f.MinimizeBox = false;
        f.ShowInTaskbar = false;
        f.ShowIcon = false;
        f.StartPosition = FormStartPosition.CenterParent;
        f.ClientSize = new Size(440, confirm ? 230 : 160);

        var lbl = new Label { Text = prompt, AutoEllipsis = true, Location = new Point(12, 12), Size = new Size(416, 20) };
        var p1 = new TextBox { UseSystemPasswordChar = true, Location = new Point(12, 36), Size = new Size(416, 23) };
        var lbl2 = new Label { Text = Tr("Repeat password:"), Location = new Point(12, 72), Size = new Size(416, 20), Visible = confirm };
        var p2 = new TextBox { UseSystemPasswordChar = true, Location = new Point(12, 96), Size = new Size(416, 23), Visible = confirm };
        var hint = new Label
        {
            Text = Tr("Without the password the file cannot be decrypted. Keep it safe."),
            Location = new Point(12, 130), Size = new Size(416, 36), Visible = confirm, Tag = "dim"
        };
        int btnY = f.ClientSize.Height - 40;
        var ok = new Button { Text = Tr("OK"), Location = new Point(252, btnY), Size = new Size(84, 28) };
        var cancel = new Button { Text = Tr("Cancel"), DialogResult = DialogResult.Cancel, Location = new Point(344, btnY), Size = new Size(84, 28) };
        ok.Click += (s, e) =>
        {
            if (p1.Text.Length == 0)
            {
                MessageBox.Show(f, Tr("Password must not be empty."), title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (confirm && p1.Text != p2.Text)
            {
                MessageBox.Show(f, Tr("The passwords do not match."), title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            f.DialogResult = DialogResult.OK;
        };
        f.Controls.AddRange(new Control[] { lbl, p1, lbl2, p2, hint, ok, cancel });
        f.AcceptButton = ok;
        f.CancelButton = cancel;
        f.ResumeLayout(false);
        f.Shown += (s, e) => p1.Focus();
        ThemeManager.Apply(f);
        return f.ShowDialog(owner) == DialogResult.OK ? p1.Text : null;
    }
}
