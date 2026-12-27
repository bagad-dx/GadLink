using System.Drawing.Drawing2D;
using GadLink.Core;

namespace GadLink.App;

/// <summary>
/// GadLink visual identity v2: clean light theme.
/// Palette taken exactly from the approved UI preview:
/// BG (246,248,247), CARD white, INK (18,32,29), MUTED (110,124,120),
/// FAINT (226,232,230), TEAL (13,118,110), TEAL_SOFT (224,242,240),
/// GREEN (34,197,94).
/// </summary>
internal static class Theme
{
    public static readonly Color Bg = Color.FromArgb(246, 248, 247);
    public static readonly Color Sidebar = Color.White;
    public static readonly Color Card = Color.White;
    public static readonly Color CardBorder = Color.FromArgb(226, 232, 230); // FAINT
    public static readonly Color InputBg = Color.FromArgb(246, 248, 247);    // BG
    public static readonly Color Accent = Color.FromArgb(13, 118, 110);       // TEAL
    public static readonly Color AccentDark = Color.FromArgb(13, 118, 110);   // TEAL (primary fill)
    public static readonly Color AccentHover = Color.FromArgb(11, 102, 95);
    public static readonly Color AccentSoft = Color.FromArgb(224, 242, 240);  // TEAL_SOFT
    public static readonly Color Blue = Color.FromArgb(13, 118, 110);
    public static readonly Color Text = Color.FromArgb(18, 32, 29);           // INK
    public static readonly Color Muted = Color.FromArgb(110, 124, 120);
    public static readonly Color Faint = Color.FromArgb(226, 232, 230);
    public static readonly Color Green = Color.FromArgb(34, 197, 94);
    public static readonly Color Danger = Color.FromArgb(220, 38, 38);
}

/// <summary>Flat white card with a large corner radius and a faint border.</summary>
internal sealed class RoundedPanel : Panel
{
    public int Radius { get; set; } = 18;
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
        var d = Math.Max(2, radius * 2);
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}

/// <summary>Line icons drawn for the sidebar navigation.</summary>
internal enum NavIcon
{
    Computer,
    Mutual,
    Phone,
    Devices,
    Settings,
    Guide,
}

/// <summary>
/// Slim white sidebar navigation button: line icon + label,
/// TEAL_SOFT pill behind the active item.
/// </summary>
internal sealed class NavButton : Button
{
    private bool _selected;
    private bool _hover;

    public NavIcon IconKind { get; set; }

    public bool Selected
    {
        get => _selected;
        set
        {
            _selected = value;
            ForeColor = value ? Theme.Accent : Theme.Muted;
            Font = new Font("Segoe UI", 10.5f, value ? FontStyle.Bold : FontStyle.Regular);
            Invalidate();
        }
    }

    public NavButton(string text, NavIcon icon = NavIcon.Computer)
    {
        Text = text;
        IconKind = icon;
        TextAlign = ContentAlignment.MiddleLeft;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        BackColor = Theme.Sidebar;
        ForeColor = Theme.Muted;
        Font = new Font("Segoe UI", 10.5f);
        Height = 48;
        Cursor = Cursors.Hand;
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        _hover = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Theme.Sidebar);

        if (_selected || _hover)
        {
            var pill = new Rectangle(0, 2, Width - 1, Height - 5);
            using var path = RoundedPanel.RoundedPath(pill, 12);
            using var fill = new SolidBrush(_selected ? Theme.AccentSoft : Theme.Bg);
            g.FillPath(fill, path);
        }

        var color = _selected ? Theme.Accent : Theme.Muted;
        DrawIcon(g, IconKind, new Rectangle(16, Height / 2 - 11, 22, 22), color);

        TextRenderer.DrawText(g, Text, Font,
            new Rectangle(50, 0, Width - 54, Height), color,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
    }

    private static void DrawIcon(Graphics g, NavIcon icon, Rectangle r, Color color)
    {
        using var pen = new Pen(color, 1.8f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round,
        };
        switch (icon)
        {
            case NavIcon.Computer:
                g.DrawRectangle(pen, r.X + 1, r.Y + 3, r.Width - 2, r.Height - 9);
                g.DrawLine(pen, r.X + r.Width / 2, r.Bottom - 6, r.X + r.Width / 2, r.Bottom - 2);
                g.DrawLine(pen, r.X + 5, r.Bottom - 2, r.Right - 5, r.Bottom - 2);
                break;
            case NavIcon.Mutual:
                // Two opposing arrows.
                g.DrawLine(pen, r.X + 2, r.Y + 7, r.Right - 4, r.Y + 7);
                g.DrawLine(pen, r.Right - 9, r.Y + 2, r.Right - 4, r.Y + 7);
                g.DrawLine(pen, r.Right - 9, r.Y + 12, r.Right - 4, r.Y + 7);
                g.DrawLine(pen, r.Right - 2, r.Y + 16, r.X + 4, r.Y + 16);
                g.DrawLine(pen, r.X + 9, r.Y + 11, r.X + 4, r.Y + 16);
                g.DrawLine(pen, r.X + 9, r.Y + 21, r.X + 4, r.Y + 16);
                break;
            case NavIcon.Phone:
                using (var path = RoundedPanel.RoundedPath(
                           new Rectangle(r.X + 5, r.Y + 1, r.Width - 10, r.Height - 2), 3))
                    g.DrawPath(pen, path);
                g.DrawLine(pen, r.X + 9, r.Bottom - 4, r.Right - 9, r.Bottom - 4);
                break;
            case NavIcon.Devices:
                g.DrawRectangle(pen, r.X + 1, r.Y + 6, 13, 12);
                g.DrawRectangle(pen, r.X + 9, r.Y + 3, 12, 15);
                break;
            case NavIcon.Settings:
                // Sliders.
                g.DrawLine(pen, r.X + 2, r.Y + 6, r.Right - 2, r.Y + 6);
                g.DrawLine(pen, r.X + 2, r.Y + 12, r.Right - 2, r.Y + 12);
                g.DrawLine(pen, r.X + 2, r.Y + 18, r.Right - 2, r.Y + 18);
                using (var fill = new SolidBrush(Theme.Sidebar))
                {
                    g.FillEllipse(fill, r.X + 12, r.Y + 3, 6, 6);
                    g.FillEllipse(fill, r.X + 4, r.Y + 9, 6, 6);
                    g.FillEllipse(fill, r.X + 13, r.Y + 15, 6, 6);
                }
                g.DrawEllipse(pen, r.X + 12, r.Y + 3, 6, 6);
                g.DrawEllipse(pen, r.X + 4, r.Y + 9, 6, 6);
                g.DrawEllipse(pen, r.X + 13, r.Y + 15, 6, 6);
                break;
            case NavIcon.Guide:
                g.DrawRectangle(pen, r.X + 4, r.Y + 2, r.Width - 8, r.Height - 4);
                g.DrawLine(pen, r.X + 8, r.Y + 2, r.X + 8, r.Bottom - 2);
                break;
        }
    }
}

/// <summary>
/// Flat rounded button. Fill/border/text come from BackColor,
/// FlatAppearance.BorderColor and ForeColor, so the existing
/// StylePrimary/StyleGhost helpers keep working unchanged.
/// </summary>
internal sealed class RoundedButton : Button
{
    private bool _hover;
    private bool _pressed;

    public int Radius { get; set; } = 12;

    public RoundedButton()
    {
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 1;
        DoubleBuffered = true;
        Cursor = Cursors.Hand;
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        _hover = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = false;
        _pressed = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        _pressed = true;
        Invalidate();
        base.OnMouseDown(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        _pressed = false;
        Invalidate();
        base.OnMouseUp(e);
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        Invalidate();
        base.OnEnabledChanged(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        // Paint the parent surface behind the rounded corners. Cards are
        // transparent-backed RoundedPanels, so use their fill color.
        var behind = Parent switch
        {
            RoundedPanel card => card.FillColor,
            { BackColor.A: 255 } parent => parent.BackColor,
            _ => Theme.Card,
        };
        g.Clear(behind);

        Color fillColor;
        Color textColor;
        Color borderColor;
        if (!Enabled)
        {
            fillColor = Theme.Bg;
            textColor = Theme.Muted;
            borderColor = Theme.Faint;
        }
        else
        {
            fillColor = _pressed
                ? FlatAppearance.MouseDownBackColor
                : _hover
                    ? FlatAppearance.MouseOverBackColor
                    : BackColor;
            if (fillColor == Color.Empty) fillColor = BackColor;
            textColor = ForeColor;
            borderColor = FlatAppearance.BorderSize > 0
                ? FlatAppearance.BorderColor
                : fillColor;
        }

        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        using (var path = RoundedPanel.RoundedPath(rect, Radius))
        {
            using var fill = new SolidBrush(fillColor);
            using var border = new Pen(borderColor, 1f);
            g.FillPath(fill, path);
            g.DrawPath(border, path);
        }

        TextRenderer.DrawText(g, Text, Font, ClientRectangle, textColor,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter
            | TextFormatFlags.EndEllipsis);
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
        Font = new Font("Segoe UI", 10f);
        ForeColor = Theme.Text;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(BackColor);

        var track = new Rectangle(0, 1, 52, 26);
        using (var path = RoundedPanel.RoundedPath(track, 13))
        using (var brush = new SolidBrush(Checked ? Theme.Accent : Theme.Faint))
            g.FillPath(brush, path);

        var thumbX = Checked ? 28 : 3;
        using (var brush = new SolidBrush(Color.White))
            g.FillEllipse(brush, thumbX, 4, 20, 20);
        if (!Checked)
        {
            using var pen = new Pen(Theme.Muted, 1f);
            g.DrawEllipse(pen, thumbX, 4, 20, 20);
        }

        if (!string.IsNullOrEmpty(Text))
        {
            TextRenderer.DrawText(g, Text, Font,
                new Rectangle(62, 0, Math.Max(0, Width - 62), Height), ForeColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
    }
}

/// <summary>
/// Simple two-monitor visual for the Komputer page. The monitor that
/// currently holds the cursor is filled TEAL_SOFT with a teal border
/// and a cursor glyph; the arrow points toward the peer's physical
/// position. All state is pushed in from MainForm.UpdateStatus().
/// </summary>
internal sealed class MonitorVisual : Panel
{
    /// <summary>True when the cursor currently lives on the peer screen.</summary>
    public bool CursorOnPeer { get; set; }

    /// <summary>True when a peer session is connected.</summary>
    public bool Connected { get; set; }

    /// <summary>Physical position of the peer relative to this PC.</summary>
    public EdgePosition PeerPosition { get; set; } = EdgePosition.Right;

    public MonitorVisual()
    {
        DoubleBuffered = true;
        BackColor = Theme.Card;
    }

    public void RefreshState(bool connected, bool cursorOnPeer, EdgePosition position)
    {
        Connected = connected;
        CursorOnPeer = cursorOnPeer;
        PeerPosition = position;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Theme.Card);

        const int monitorW = 230;
        const int monitorH = 128;
        var y = 6;
        var leftX = Math.Max(0, Width / 2 - monitorW - 78);
        var rightX = Math.Min(Width - monitorW, Width / 2 + 78);
        var left = new Rectangle(leftX, y, monitorW, monitorH);
        var right = new Rectangle(rightX, y, monitorW, monitorH);

        DrawMonitor(g, left, active: !CursorOnPeer);
        DrawMonitor(g, right, active: CursorOnPeer && Connected);

        // Direction arrow between the monitors, pointing at the peer side.
        var cx = Width / 2;
        var cy = y + monitorH / 2;
        using var pen = new Pen(Connected ? Theme.Accent : Theme.Muted, 2.4f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round,
        };
        const int len = 52;
        const int head = 13;
        switch (PeerPosition)
        {
            case EdgePosition.Left:
                g.DrawLine(pen, cx + len / 2, cy, cx - len / 2, cy);
                g.DrawLine(pen, cx - len / 2, cy, cx - len / 2 + head, cy - head + 3);
                g.DrawLine(pen, cx - len / 2, cy, cx - len / 2 + head, cy + head - 3);
                break;
            case EdgePosition.Top:
                g.DrawLine(pen, cx, cy + len / 2, cx, cy - len / 2);
                g.DrawLine(pen, cx, cy - len / 2, cx - head + 3, cy - len / 2 + head);
                g.DrawLine(pen, cx, cy - len / 2, cx + head - 3, cy - len / 2 + head);
                break;
            case EdgePosition.Bottom:
                g.DrawLine(pen, cx, cy - len / 2, cx, cy + len / 2);
                g.DrawLine(pen, cx, cy + len / 2, cx - head + 3, cy + len / 2 - head);
                g.DrawLine(pen, cx, cy + len / 2, cx + head - 3, cy + len / 2 - head);
                break;
            default: // Right
                g.DrawLine(pen, cx - len / 2, cy, cx + len / 2, cy);
                g.DrawLine(pen, cx + len / 2, cy, cx + len / 2 - head, cy - head + 3);
                g.DrawLine(pen, cx + len / 2, cy, cx + len / 2 - head, cy + head - 3);
                break;
        }
    }

    private static void DrawMonitor(Graphics g, Rectangle rect, bool active)
    {
        using (var path = RoundedPanel.RoundedPath(rect, 14))
        {
            using var fill = new SolidBrush(active ? Theme.AccentSoft : Theme.Bg);
            using var border = new Pen(active ? Theme.Accent : Theme.Muted, active ? 2f : 1.4f);
            g.FillPath(fill, path);
            g.DrawPath(border, path);
        }

        // Stand.
        using (var pen = new Pen(active ? Theme.Accent : Theme.Muted, 2f)
               { StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            var cx = rect.X + rect.Width / 2;
            g.DrawLine(pen, cx, rect.Bottom + 2, cx, rect.Bottom + 18);
            g.DrawLine(pen, cx - 34, rect.Bottom + 18, cx + 34, rect.Bottom + 18);
        }

        if (!active) return;

        // Cursor glyph in the middle of the active monitor.
        var px = rect.X + rect.Width / 2 - 11;
        var py = rect.Y + rect.Height / 2 - 16;
        var points = new[]
        {
            new Point(px, py),
            new Point(px, py + 34),
            new Point(px + 9, py + 26),
            new Point(px + 14, py + 38),
            new Point(px + 20, py + 35),
            new Point(px + 15, py + 24),
            new Point(px + 26, py + 24),
        };
        using var cursorFill = new SolidBrush(Theme.Accent);
        g.FillPolygon(cursorFill, points);
    }
}
