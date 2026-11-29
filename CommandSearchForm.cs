namespace FileCommander;

/// <summary>
/// Command search (Ctrl+Shift+P): type part of a menu command's name and run it.
/// The list comes from the menu itself, so it is always in the current language.
/// </summary>
public class CommandSearchForm : Form
{
    readonly TextBox query;
    readonly ListView list;
    readonly List<(string Text, string Keys, ToolStripMenuItem Item)> all;

    /// <summary>The menu item the user chose (null if the search was cancelled).</summary>
    public ToolStripMenuItem Chosen { get; private set; }

    public CommandSearchForm(IEnumerable<(string Text, string Keys, ToolStripMenuItem Item)> commands)
    {
        all = commands.ToList();

        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = ThemeManager.UiFont;
        Text = Tr("Search commands");
        FormBorderStyle = FormBorderStyle.SizableToolWindow;
        ShowInTaskbar = false;
        ShowIcon = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(620, 420);
        MinimumSize = new Size(420, 260);

        query = new TextBox { Dock = DockStyle.Top, PlaceholderText = Tr("Type a command name…") };
        query.TextChanged += (s, e) => Filter();
        query.KeyDown += OnKey;

        list = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            HeaderStyle = ColumnHeaderStyle.None,
            MultiSelect = false,
            BorderStyle = BorderStyle.None
        };
        list.Columns.Add(Tr("Command"), 400);
        list.Columns.Add(Tr("Shortcut"), 180);
        list.KeyDown += OnKey;
        list.DoubleClick += (s, e) => Run();

        Controls.Add(list);
        Controls.Add(query);
        ResumeLayout(false);
        ThemeManager.Apply(this);
        Shown += (s, e) => { query.Focus(); Filter(); };
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        switch (e.KeyCode)
        {
            case Keys.Down: e.SuppressKeyPress = true; MoveSelection(1); break;
            case Keys.Up: e.SuppressKeyPress = true; MoveSelection(-1); break;
            case Keys.Enter: e.SuppressKeyPress = true; Run(); break;
            case Keys.Escape: e.SuppressKeyPress = true; DialogResult = DialogResult.Cancel; Close(); break;
        }
    }

    void Filter()
    {
        string q = query.Text.Trim();
        list.BeginUpdate();
        list.Items.Clear();
        foreach (var c in all)
        {
            if (q.Length > 0 && !c.Text.Contains(q, StringComparison.OrdinalIgnoreCase)) continue;
            list.Items.Add(new ListViewItem(new[] { c.Text, c.Keys }) { Tag = c.Item });
        }
        list.EndUpdate();
        if (list.Items.Count > 0) Select(0);
    }

    void Select(int i)
    {
        list.SelectedItems.Clear();
        list.Items[i].Selected = true;
        list.Items[i].Focused = true;
        list.EnsureVisible(i);
    }

    void MoveSelection(int delta)
    {
        if (list.Items.Count == 0) return;
        int cur = list.SelectedIndices.Count > 0 ? list.SelectedIndices[0] : -1;
        Select(Math.Clamp(cur + delta, 0, list.Items.Count - 1));
    }

    void Run()
    {
        if (list.SelectedItems.Count == 0) return;
        Chosen = (ToolStripMenuItem)list.SelectedItems[0].Tag;
        DialogResult = DialogResult.OK;
        Close();
    }
}
