using System.Drawing.Drawing2D;

namespace GadLink.App;

/// <summary>GadLink visual identity: deep navy surfaces, teal-to-blue accent.</summary>
internal static class Theme
{
    public static readonly Color Bg = Color.FromArgb(10, 15, 28);
    public static readonly Color Sidebar = Color.FromArgb(13, 21, 38);
    public static readonly Color Card = Color.FromArgb(19, 29, 51);
    public static readonly Color CardBorder = Color.FromArgb(34, 48, 76);
    public static readonly Color InputBg = Color.FromArgb(11, 19, 34);
    public static readonly Color Accent = Color.FromArgb(20, 184, 166);
    public static readonly Color AccentDark = Color.FromArgb(13, 148, 136);
    public static readonly Color Blue = Color.FromArgb(37, 99, 235);
    public static readonly Color Text = Color.FromArgb(232, 238, 247);
    public static readonly Color Muted = Color.FromArgb(147, 164, 188);
    public static readonly Color Danger = Color.FromArgb(248, 113, 113);
}

/// <summary>Rounded card panel with a subtle border.</summary>
internal sealed class RoundedPanel : Panel
{
    public int Radius { get; set; } = 14;
    public Color FillColor { get; set; } = Theme.Card;
    public Color BorderColor { get; set; } = Theme.CardBorder;

    public RoundedPanel()
    {
        DoubleBuffered = true;
        BackColor = Color.Transparent;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = RoundedPath(rect, Radius);
        using var fill = new SolidBrush(FillColor);
        using var border = new Pen(BorderColor, 1f);
        e.Graphics.FillPath(fill, path);
        e.Graphics.DrawPath(border, path);
    }

    internal static GraphicsPath RoundedPath(Rectangle rect, int radius)
    {
        var path = new GraphicsPath();
        var d = radius * 2;
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}

/// <summary>Sidebar navigation button with a selected pill state.</summary>
internal sealed class NavButton : Button
{
    private bool _selected;

    public bool Selected
    {
        get => _selected;
        set
        {
            _selected = value;
            BackColor = value ? Color.FromArgb(23, 42, 66) : Theme.Sidebar;
            ForeColor = value ? Theme.Text : Theme.Muted;
            Font = new Font("Segoe UI", 10.5f, value ? FontStyle.Bold : FontStyle.Regular);
        }
    }

    public NavButton(string text)
    {
        Text = "   " + text;
        TextAlign = ContentAlignment.MiddleLeft;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        FlatAppearance.MouseOverBackColor = Color.FromArgb(20, 34, 56);
        FlatAppearance.MouseDownBackColor = Color.FromArgb(23, 42, 66);
        BackColor = Theme.Sidebar;
        ForeColor = Theme.Muted;
        Font = new Font("Segoe UI", 10.5f);
        Height = 44;
        Cursor = Cursors.Hand;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (!_selected) return;
        using var brush = new SolidBrush(Theme.Accent);
        e.Graphics.FillRectangle(brush, 0, 10, 4, Height - 20);
    }
}

/// <summary>Modern toggle switch that still behaves like a CheckBox.</summary>
internal sealed class ToggleSwitch : CheckBox
{
    public ToggleSwitch()
    {
        AutoSize = false;
        Height = 28;
        Cursor = Cursors.Hand;
        Font = new Font("Segoe UI", 9.5f);
        ForeColor = Theme.Text;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(BackColor);

        var track = new Rectangle(0, 4, 46, 20);
        using (var path = RoundedPanel.RoundedPath(track, 10))
        using (var brush = new SolidBrush(Checked ? Theme.AccentDark : Color.FromArgb(51, 65, 85)))
            g.FillPath(brush, path);

        var thumbX = Checked ? 27 : 3;
        using (var brush = new SolidBrush(Color.White))
            g.FillEllipse(brush, thumbX, 7, 14, 14);

        TextRenderer.DrawText(g, Text, Font, new Point(56, 4), ForeColor,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
    }
}
