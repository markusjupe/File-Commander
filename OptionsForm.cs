namespace FileCommander;

/// <summary>Options: UI font size (slider with live preview) and language.</summary>
public class OptionsForm : Form
{
    readonly TrackBar slider;
    readonly ComboBox lang;
    readonly Label sizeLabel, preview;

    public float FontSize => slider.Value;
    public string LanguageCode => lang.SelectedIndex == 1 ? "de" : "en";

    public OptionsForm(float fontSize, string language)
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = ThemeManager.UiFont;
        Text = Tr("Options");
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        ShowIcon = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(480, 300);

        var lblLang = new Label { Text = Tr("Language"), AutoSize = true, Location = new Point(16, 20) };
        lang = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(160, 16), Width = 200 };
        lang.Items.AddRange(new object[] { "English", "Deutsch" });
        lang.SelectedIndex = language == "de" ? 1 : 0;

        var lblSize = new Label { Text = Tr("Font size"), AutoSize = true, Location = new Point(16, 66) };
        slider = new TrackBar
        {
            Minimum = 8,
            Maximum = 12,
            TickFrequency = 1,
            SmallChange = 1,
            LargeChange = 1,
            Value = Math.Clamp((int)Math.Round(fontSize), 8, 12),
            Location = new Point(156, 58),
            Width = 230
        };
        sizeLabel = new Label { AutoSize = true, Location = new Point(396, 66) };
        slider.ValueChanged += (s, e) => UpdatePreview();

        var lblPreview = new Label { Text = Tr("Preview"), AutoSize = true, Location = new Point(16, 110) };
        preview = new Label
        {
            Text = Tr("Sample text: The quick brown fox jumps over the lazy dog."),
            Location = new Point(16, 134),
            Size = new Size(448, 70),
            BorderStyle = BorderStyle.FixedSingle,
            Padding = new Padding(8)
        };

        var ok = new Button { Text = Tr("OK"), DialogResult = DialogResult.OK, Location = new Point(276, 252), Size = new Size(88, 30) };
        var cancel = new Button { Text = Tr("Cancel"), DialogResult = DialogResult.Cancel, Location = new Point(372, 252), Size = new Size(88, 30) };
        Controls.AddRange(new Control[] { lblLang, lang, lblSize, slider, sizeLabel, lblPreview, preview, ok, cancel });
        AcceptButton = ok;
        CancelButton = cancel;

        ResumeLayout(false);
        UpdatePreview();
        ThemeManager.Apply(this);
    }

    void UpdatePreview()
    {
        sizeLabel.Text = $"{slider.Value} pt";
        preview.Font = new Font(ThemeManager.UiFont.FontFamily, slider.Value, GraphicsUnit.Point);
    }
}
