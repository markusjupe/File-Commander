using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace FileCommander;

public enum IconTint { Fore, Accent, Red, Amber, Green }

/// <summary>Glyph + tint for an icon drawn from the Windows icon font (Segoe Fluent Icons / MDL2 Assets).</summary>
public record IconSpec(char Glyph, IconTint Tint = IconTint.Fore);

public interface IThemable
{
    void ApplyTheme(Theme t);
}

/// <summary>Segoe Fluent Icons / Segoe MDL2 Assets code points.</summary>
public static class Glyph
{
    public const char Refresh = '', Back = '', Forward = '', Up = '', Add = '',
        View = '', Edit = '', Copy = '', Move = '', NewFolder = '', NewFile = '',
        Delete = '', Find = '', Rename = '', CompareDirs = '', Sync = '',
        CompareFiles = '', Zip = '', Unzip = '', Checksum = '', Hidden = '',
        Swap = '', Terminal = '', Explorer = '', Sun = '', Moon = '',
        Info = '', Star = '', Drive = '', Close = '', Check = '', Exit = '',
        Paste = '', Cut = '', OpenWith = '', Filter = '', Settings = '',
        Help = '', Keyboard = '', Pie = '', ChevronRight = '', ChevronDown = '',
        Play = '', Stop = '';
}

public sealed class Theme
{
    public bool Dark;
    public Color Back, Strip, Fore, GrayText, ListBack, ListFore, InputBack, ButtonBack, Border,
        Accent, AccentFore, Hover, Pressed, Checked,
        Red, Green, Blue, Orange, Amber,
        DiffChanged, DiffDeleted, DiffInserted, DiffInfo, DiffFore;

    public static readonly Theme Light = new()
    {
        Dark = false,
        Back = Color.FromArgb(243, 243, 243),
        Strip = Color.FromArgb(249, 249, 249),
        Fore = Color.FromArgb(28, 28, 28),
        GrayText = Color.FromArgb(112, 112, 112),
        ListBack = Color.White,
        ListFore = Color.FromArgb(20, 20, 20),
        InputBack = Color.White,
        ButtonBack = Color.FromArgb(253, 253, 253),
        Border = Color.FromArgb(214, 214, 214),
        Accent = Color.FromArgb(0, 95, 184),
        AccentFore = Color.White,
        Hover = Color.FromArgb(232, 240, 250),
        Pressed = Color.FromArgb(204, 224, 245),
        Checked = Color.FromArgb(219, 233, 249),
        Red = Color.FromArgb(196, 43, 28),
        Green = Color.FromArgb(16, 124, 16),
        Blue = Color.FromArgb(0, 95, 184),
        Orange = Color.FromArgb(202, 100, 0),
        Amber = Color.FromArgb(214, 152, 0),
        DiffChanged = Color.FromArgb(255, 246, 190),
        DiffDeleted = Color.FromArgb(255, 222, 222),
        DiffInserted = Color.FromArgb(218, 248, 218),
        DiffInfo = Color.FromArgb(225, 236, 255),
        DiffFore = Color.Black
    };

    public static readonly Theme DarkTheme = new()
    {
        Dark = true,
        Back = Color.FromArgb(32, 32, 32),
        Strip = Color.FromArgb(40, 40, 40),
        Fore = Color.FromArgb(232, 232, 232),
        GrayText = Color.FromArgb(150, 150, 150),
        ListBack = Color.FromArgb(25, 25, 25),
        ListFore = Color.FromArgb(225, 225, 225),
        InputBack = Color.FromArgb(48, 48, 48),
        ButtonBack = Color.FromArgb(52, 52, 52),
        Border = Color.FromArgb(72, 72, 72),
        Accent = Color.FromArgb(0, 103, 192),
        AccentFore = Color.White,
        Hover = Color.FromArgb(60, 60, 60),
        Pressed = Color.FromArgb(78, 78, 78),
        Checked = Color.FromArgb(48, 62, 82),
        Red = Color.FromArgb(255, 120, 110),
        Green = Color.FromArgb(108, 203, 95),
        Blue = Color.FromArgb(96, 170, 255),
        Orange = Color.FromArgb(255, 170, 80),
        Amber = Color.FromArgb(255, 200, 60),
        DiffChanged = Color.FromArgb(82, 72, 20),
        DiffDeleted = Color.FromArgb(92, 36, 36),
        DiffInserted = Color.FromArgb(30, 76, 36),
        DiffInfo = Color.FromArgb(30, 50, 82),
        DiffFore = Color.FromArgb(235, 235, 235)
    };

    public Color Tint(IconTint t) => t switch
    {
        IconTint.Accent => Blue,
        IconTint.Red => Red,
        IconTint.Amber => Amber,
        IconTint.Green => Green,
        _ => Fore
    };
}

/// <summary>Renders icon-font glyphs to cached bitmaps.</summary>
public static class Icons
{
    static readonly Dictionary<(char, int, int), Bitmap> cache = new();
    static FontFamily family;
    static bool resolved;

    static FontFamily Family
    {
        get
        {
            if (resolved) return family;
            resolved = true;
            foreach (var name in new[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" })
            {
                try { family = new FontFamily(name); break; } catch { }
            }
            return family;
        }
    }

    public static int Size(Control c) => (int)Math.Round(16 * (c?.DeviceDpi ?? 96) / 96.0);

    public static Bitmap Get(char glyph, Color color, int px)
    {
        var key = (glyph, color.ToArgb(), px);
        if (cache.TryGetValue(key, out var bmp)) return bmp;
        bmp = new Bitmap(px, px);
        var fam = Family;
        if (fam != null)
        {
            using var g = Graphics.FromImage(bmp);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using var path = new GraphicsPath();
            path.AddString(glyph.ToString(), fam, (int)FontStyle.Regular, px * 0.94f, PointF.Empty, StringFormat.GenericTypographic);
            var b = path.GetBounds();
            if (b.Width > 0 && b.Height > 0)
            {
                using var m = new Matrix();
                m.Translate(px / 2f - (b.X + b.Width / 2f), px / 2f - (b.Y + b.Height / 2f));
                path.Transform(m);
                using var br = new SolidBrush(color);
                g.FillPath(br, path);
            }
        }
        cache[key] = bmp;
        return bmp;
    }

    public static Bitmap Get(IconSpec spec, Theme t, int px) => Get(spec.Glyph, t.Tint(spec.Tint), px);
}

/// <summary>A button showing an icon-font glyph (optionally with text).</summary>
public class IconButton : Button
{
    public IconSpec Icon;
    public bool Borderless;
}

public static class ThemeManager
{
    public static Theme Current { get; private set; } = Theme.Light;
    public static event Action Changed;

    /// <summary>UI font size in points (8–12), set in the Options dialog.</summary>
    public static float FontSize { get; private set; } = 9f;
    public static Font UiFont { get; private set; } = MakeFont(9f);

    static Font MakeFont(float size) =>
        new(SystemFonts.MessageBoxFont?.FontFamily ?? FontFamily.GenericSansSerif, size, GraphicsUnit.Point);

    public static void SetFontSize(float size)
    {
        FontSize = Math.Clamp(size, 8f, 12f);
        UiFont = MakeFont(FontSize);
    }

    /// <summary>Scales a pixel size that was designed for the 9 pt default font.</summary>
    public static int Scale(int px) => (int)Math.Round(px * FontSize / 9f);

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    static extern int SetWindowTheme(IntPtr hWnd, string appName, string idList);

    [DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    public static bool SystemPrefersDark()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch { return false; }
    }

    public static void Set(bool dark)
    {
        Current = dark ? Theme.DarkTheme : Theme.Light;
        ToolStripManager.Renderer = new ThemedRenderer(Current);
        foreach (var f in Application.OpenForms.Cast<Form>().ToList()) Apply(f);
        Changed?.Invoke();
    }

    public static void Apply(Control root) => ApplyRec(root, Current, Icons.Size(root));

    static void ApplyRec(Control c, Theme t, int px)
    {
        switch (c)
        {
            case Form f:
                f.BackColor = t.Back;
                f.ForeColor = t.Fore;
                if (!ReferenceEquals(f.Font, UiFont)) f.Font = UiFont;
                Native(f);
                break;
            case ListView lv:
                lv.BackColor = t.ListBack;
                lv.ForeColor = t.ListFore;
                AttachHeaderPainter(lv);
                Native(lv);
                break;
            case TextBox tb:
                if (tb.Tag as string == "path") break;
                tb.BackColor = tb.Multiline ? t.ListBack : t.InputBack;
                tb.ForeColor = t.Fore;
                if (tb.Multiline) Native(tb);
                break;
            case ComboBox cb:
                cb.BackColor = t.InputBack;
                cb.ForeColor = t.Fore;
                cb.FlatStyle = t.Dark ? FlatStyle.Flat : FlatStyle.Standard;
                Native(cb);
                break;
            case NumericUpDown nud:
                nud.BackColor = t.InputBack;
                nud.ForeColor = t.Fore;
                break;
            case IconButton ib:
                ib.FlatStyle = FlatStyle.Flat;
                ib.UseVisualStyleBackColor = false;
                ib.BackColor = ib.Borderless ? t.Back : t.ButtonBack;
                ib.ForeColor = t.Fore;
                ib.FlatAppearance.BorderSize = ib.Borderless ? 0 : 1;
                ib.FlatAppearance.BorderColor = t.Border;
                ib.FlatAppearance.MouseOverBackColor = t.Hover;
                ib.FlatAppearance.MouseDownBackColor = t.Pressed;
                if (ib.Icon != null) ib.Image = Icons.Get(ib.Icon, t, px);
                break;
            case Button b:
                b.FlatStyle = FlatStyle.Flat;
                b.UseVisualStyleBackColor = false;
                b.BackColor = t.ButtonBack;
                b.ForeColor = t.Fore;
                b.FlatAppearance.BorderColor = t.Border;
                b.FlatAppearance.MouseOverBackColor = t.Hover;
                b.FlatAppearance.MouseDownBackColor = t.Pressed;
                break;
            case ToolStrip ts:
                ts.RenderMode = ToolStripRenderMode.ManagerRenderMode;
                ts.BackColor = t.Strip;
                ts.ForeColor = t.Fore;
                ApplyItems(ts.Items, t, px);
                break;
            case SplitContainer sc:
                sc.BackColor = t.Border;
                break;
            case Label l:
                if (l.Tag as string == "keep") break;
                l.ForeColor = l.Tag as string == "dim" ? t.GrayText : t.Fore;
                break;
            case CheckBox chk:
                chk.ForeColor = t.Fore;
                break;
            case PictureBox:
            case ProgressBar:
                break;
            default:
                c.BackColor = t.Back;
                c.ForeColor = t.Fore;
                break;
        }
        if (c.ContextMenuStrip != null)
        {
            c.ContextMenuStrip.Font = UiFont;
            ApplyItems(c.ContextMenuStrip.Items, t, px);
        }
        foreach (Control ch in c.Controls) ApplyRec(ch, t, px);
        if (c is IThemable th) th.ApplyTheme(t);
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ListView, object> headerPainted = new();

    /// <summary>
    /// Dark mode: the native header draws black text on the dark background, so the column headers
    /// are painted here with light blue text. Light mode keeps the native header.
    /// </summary>
    static void AttachHeaderPainter(ListView lv)
    {
        if (headerPainted.TryGetValue(lv, out _) || lv.OwnerDraw) return;   // lists that draw themselves keep their own code
        headerPainted.Add(lv, new object());
        lv.OwnerDraw = true;
        lv.DrawColumnHeader += (s, e) =>
        {
            var t = Current;
            if (!t.Dark) { e.DrawDefault = true; return; }
            using (var back = new SolidBrush(t.Strip)) e.Graphics.FillRectangle(back, e.Bounds);
            using (var pen = new Pen(t.Border))
            {
                e.Graphics.DrawLine(pen, e.Bounds.Right - 1, e.Bounds.Top, e.Bounds.Right - 1, e.Bounds.Bottom - 1);
                e.Graphics.DrawLine(pen, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right - 1, e.Bounds.Bottom - 1);
            }
            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix |
                        (e.Header.TextAlign == HorizontalAlignment.Right ? TextFormatFlags.Right
                         : e.Header.TextAlign == HorizontalAlignment.Center ? TextFormatFlags.HorizontalCenter
                         : TextFormatFlags.Left);
            TextRenderer.DrawText(e.Graphics, e.Header.Text, lv.Font, Rectangle.Inflate(e.Bounds, -6, 0), t.Blue, flags);
        };
        // rows: in dark mode the native selection keeps black text on the gray inactive selection,
        // so the rows are drawn here with the theme colours (light mode keeps the native drawing)
        // only the details list is painted here; the grid (LargeIcon) view always uses the native drawing
        lv.DrawItem += (s, e) =>
        {
            if (Current.Dark && lv.View == View.LargeIcon) { DrawGridItem(lv, e, Current); return; }
            if (!Current.Dark || lv.View != View.Details) e.DrawDefault = true;
        };
        lv.DrawSubItem += (s, e) =>
        {
            var t = Current;
            if (!t.Dark || lv.View != View.Details) { e.DrawDefault = true; return; }
            bool selected = e.Item.Selected;
            bool focusedSel = selected && lv.Focused;
            Color back = focusedSel ? t.Accent : selected ? t.Checked
                       : e.Item.BackColor.IsEmpty ? t.ListBack : e.Item.BackColor;
            Color fore = focusedSel ? t.AccentFore : e.Item.ForeColor.IsEmpty ? t.ListFore : e.Item.ForeColor;
            using (var br = new SolidBrush(back)) e.Graphics.FillRectangle(br, e.Bounds);

            var r = Rectangle.Inflate(e.Bounds, -4, 0);
            // icon of the name column
            if (e.ColumnIndex == 0 && lv.SmallImageList != null && e.Item.ImageIndex >= 0 &&
                e.Item.ImageIndex < lv.SmallImageList.Images.Count)
            {
                var img = lv.SmallImageList.Images[e.Item.ImageIndex];
                int y = e.Bounds.Top + (e.Bounds.Height - img.Height) / 2;
                e.Graphics.DrawImage(img, r.Left, y, img.Width, img.Height);
                r = Rectangle.FromLTRB(r.Left + img.Width + 4, r.Top, r.Right, r.Bottom);
            }
            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix |
                        (e.Header.TextAlign == HorizontalAlignment.Right ? TextFormatFlags.Right
                         : e.Header.TextAlign == HorizontalAlignment.Center ? TextFormatFlags.HorizontalCenter
                         : TextFormatFlags.Left);
            TextRenderer.DrawText(e.Graphics, e.SubItem.Text, e.Item.Font ?? lv.Font, r, fore, flags);
        };
    }

    /// <summary>Dark-mode grid item: picture above, name below, both in the theme colours.</summary>
    static void DrawGridItem(ListView lv, DrawListViewItemEventArgs e, Theme t)
    {
        bool selected = e.Item.Selected;
        bool active = selected && lv.Focused;
        using (var back = new SolidBrush(active ? t.Accent : selected ? t.Checked : t.ListBack))
            e.Graphics.FillRectangle(back, e.Bounds);

        int textH = lv.Font.Height + 6;
        var pic = new Rectangle(e.Bounds.Left, e.Bounds.Top, e.Bounds.Width, Math.Max(0, e.Bounds.Height - textH));
        var images = lv.LargeImageList;
        if (images != null && e.Item.ImageIndex >= 0 && e.Item.ImageIndex < images.Images.Count)
        {
            var img = images.Images[e.Item.ImageIndex];
            e.Graphics.DrawImage(img, pic.Left + (pic.Width - img.Width) / 2, pic.Top + (pic.Height - img.Height) / 2, img.Width, img.Height);
        }

        var textRect = new Rectangle(e.Bounds.Left + 2, e.Bounds.Bottom - textH, e.Bounds.Width - 4, textH);
        Color fore = active ? t.AccentFore : t.ListFore;
        TextRenderer.DrawText(e.Graphics, e.Item.Text, lv.Font, textRect, fore,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }

    public static void ApplyItems(ToolStripItemCollection items, Theme t, int px)
    {
        foreach (ToolStripItem it in items)
        {
            it.Font = UiFont;
            if (it.Tag is IconSpec spec)
            {
                it.ImageScaling = ToolStripItemImageScaling.None;
                it.Image = Icons.Get(spec, t, px);
            }
            it.ForeColor = it.Tag as string == "dim" ? t.GrayText : t.Fore;
            if (it is ToolStripDropDownItem dd && dd.HasDropDownItems) ApplyItems(dd.DropDownItems, t, px);
        }
    }

    static void Native(Control c)
    {
        if (!c.IsHandleCreated)
        {
            c.HandleCreated -= OnHandleCreated;
            c.HandleCreated += OnHandleCreated;
            return;
        }
        ApplyNative(c);
    }

    static void OnHandleCreated(object s, EventArgs e) => ApplyNative((Control)s);

    static void ApplyNative(Control c)
    {
        bool d = Current.Dark;
        try
        {
            switch (c)
            {
                case Form f:
                    int v = d ? 1 : 0;
                    if (DwmSetWindowAttribute(f.Handle, 20, ref v, 4) != 0) DwmSetWindowAttribute(f.Handle, 19, ref v, 4);
                    break;
                case ListView lv:
                    SetWindowTheme(lv.Handle, d ? "DarkMode_Explorer" : "Explorer", null);
                    var header = SendMessage(lv.Handle, 0x101F, IntPtr.Zero, IntPtr.Zero); // LVM_GETHEADER
                    if (header != IntPtr.Zero)
                    {
                        if (d) SetWindowTheme(header, "DarkMode_ItemsView", null);
                        else SetWindowTheme(header, null, null);
                    }
                    break;
                case TextBox tb:
                    SetWindowTheme(tb.Handle, d ? "DarkMode_Explorer" : "Explorer", null);
                    break;
                case ComboBox cb:
                    if (d) SetWindowTheme(cb.Handle, "DarkMode_CFD", null);
                    else SetWindowTheme(cb.Handle, null, null);
                    break;
            }
        }
        catch { }
    }
}

sealed class ThemedColorTable : ProfessionalColorTable
{
    readonly Theme t;
    public ThemedColorTable(Theme t) { this.t = t; UseSystemColors = false; }

    public override Color MenuItemSelected => t.Hover;
    public override Color MenuItemSelectedGradientBegin => t.Hover;
    public override Color MenuItemSelectedGradientEnd => t.Hover;
    public override Color MenuItemBorder => t.Hover;
    public override Color MenuItemPressedGradientBegin => t.Pressed;
    public override Color MenuItemPressedGradientMiddle => t.Pressed;
    public override Color MenuItemPressedGradientEnd => t.Pressed;
    public override Color MenuBorder => t.Border;
    public override Color ToolStripDropDownBackground => t.Strip;
    public override Color ImageMarginGradientBegin => t.Strip;
    public override Color ImageMarginGradientMiddle => t.Strip;
    public override Color ImageMarginGradientEnd => t.Strip;
    public override Color MenuStripGradientBegin => t.Strip;
    public override Color MenuStripGradientEnd => t.Strip;
    public override Color ToolStripGradientBegin => t.Strip;
    public override Color ToolStripGradientMiddle => t.Strip;
    public override Color ToolStripGradientEnd => t.Strip;
    public override Color ToolStripBorder => t.Strip;
    public override Color ToolStripContentPanelGradientBegin => t.Back;
    public override Color ToolStripContentPanelGradientEnd => t.Back;
    public override Color StatusStripGradientBegin => t.Strip;
    public override Color StatusStripGradientEnd => t.Strip;
    public override Color ButtonSelectedHighlight => t.Hover;
    public override Color ButtonSelectedGradientBegin => t.Hover;
    public override Color ButtonSelectedGradientMiddle => t.Hover;
    public override Color ButtonSelectedGradientEnd => t.Hover;
    public override Color ButtonSelectedBorder => t.Border;
    public override Color ButtonSelectedHighlightBorder => t.Border;
    public override Color ButtonPressedGradientBegin => t.Pressed;
    public override Color ButtonPressedGradientMiddle => t.Pressed;
    public override Color ButtonPressedGradientEnd => t.Pressed;
    public override Color ButtonPressedBorder => t.Border;
    public override Color ButtonPressedHighlight => t.Pressed;
    public override Color ButtonCheckedGradientBegin => t.Checked;
    public override Color ButtonCheckedGradientMiddle => t.Checked;
    public override Color ButtonCheckedGradientEnd => t.Checked;
    public override Color ButtonCheckedHighlight => t.Checked;
    public override Color ButtonCheckedHighlightBorder => t.Accent;
    public override Color CheckBackground => t.Checked;
    public override Color CheckSelectedBackground => t.Hover;
    public override Color CheckPressedBackground => t.Pressed;
    public override Color SeparatorDark => t.Border;
    public override Color SeparatorLight => t.Strip;
    public override Color OverflowButtonGradientBegin => t.Strip;
    public override Color OverflowButtonGradientMiddle => t.Strip;
    public override Color OverflowButtonGradientEnd => t.Strip;
    public override Color GripDark => t.Border;
    public override Color GripLight => t.Strip;
}

sealed class ThemedRenderer : ToolStripProfessionalRenderer
{
    readonly Theme t;

    public ThemedRenderer(Theme t) : base(new ThemedColorTable(t))
    {
        this.t = t;
        RoundedEdges = false;
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = !e.Item.Enabled ? t.GrayText : e.Item.Tag as string == "dim" ? t.GrayText : t.Fore;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = t.Fore;
        base.OnRenderArrow(e);
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        if (e.ToolStrip is ToolStripDropDown) base.OnRenderToolStripBorder(e);
    }

    protected override void OnRenderButtonBackground(ToolStripItemRenderEventArgs e)
    {
        base.OnRenderButtonBackground(e);
        // accent underline for the selected tab / current drive
        if (e.Item is ToolStripButton { Checked: true } && e.ToolStrip?.Tag as string == "tabs")
        {
            using var b = new SolidBrush(t.Accent);
            int h = Math.Max(2, e.Item.Height / 12);
            e.Graphics.FillRectangle(b, 1, e.Item.Height - h, e.Item.Width - 2, h);
        }
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        var r = e.ImageRectangle;
        using (var b = new SolidBrush(t.Checked)) e.Graphics.FillRectangle(b, r);
        int px = Math.Max(10, r.Height - 4);
        var img = Icons.Get(Glyph.Check, t.Fore, px);
        e.Graphics.DrawImage(img, r.X + (r.Width - px) / 2, r.Y + (r.Height - px) / 2, px, px);
    }
}
