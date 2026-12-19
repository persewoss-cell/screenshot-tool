using System.Drawing.Drawing2D;

namespace WinCapture;

internal enum ToolIcon { Cancel, Region, Window, Unit, FullScreen, Scroll, FixedSize, List, Menu }

/// <summary>실행창 버튼 아이콘을 벡터로 그립니다 (어떤 DPI에서도 선명하게).</summary>
internal static class IconPainter
{
    public static void Draw(Graphics g, ToolIcon icon, RectangleF box, Color color)
    {
        var state = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float s = Math.Min(box.Width, box.Height) / 24f;
        g.TranslateTransform(box.X + (box.Width - 24 * s) / 2, box.Y + (box.Height - 24 * s) / 2);
        g.ScaleTransform(s, s);

        using var pen = new Pen(color, 2f) { LineJoin = LineJoin.Miter, StartCap = LineCap.Square, EndCap = LineCap.Square };
        using var brush = new SolidBrush(color);

        switch (icon)
        {
            case ToolIcon.Cancel:
            {
                using var red = new Pen(Color.FromArgb(220, 50, 47), 2f);
                g.DrawEllipse(red, 3, 3, 18, 18);
                g.DrawLine(red, 8.5f, 8.5f, 15.5f, 15.5f);
                g.DrawLine(red, 15.5f, 8.5f, 8.5f, 15.5f);
                break;
            }
            case ToolIcon.Region:
                g.DrawLines(pen, new PointF[] { new(18, 11), new(18, 4), new(4, 4), new(4, 18), new(11, 18) });
                g.DrawLine(pen, 18, 14, 18, 22);
                g.DrawLine(pen, 14, 18, 22, 18);
                break;
            case ToolIcon.Window:
                g.DrawRectangle(pen, 4, 4, 16, 16);
                g.DrawLine(pen, 4, 9, 20, 9);
                g.FillRectangle(brush, 15, 5.5f, 3, 2);
                break;
            case ToolIcon.Unit:
                g.DrawRectangle(pen, 4, 4, 5, 16);
                g.DrawRectangle(pen, 13, 4, 7, 6);
                g.DrawRectangle(pen, 13, 14, 7, 6);
                break;
            case ToolIcon.FullScreen:
                g.DrawRectangle(pen, 3, 3, 18, 18);
                using (var thin = new Pen(color, 1.6f))
                {
                    g.DrawLines(thin, new PointF[] { new(7, 10), new(7, 7), new(10, 7) });
                    g.DrawLines(thin, new PointF[] { new(14, 7), new(17, 7), new(17, 10) });
                    g.DrawLines(thin, new PointF[] { new(7, 14), new(7, 17), new(10, 17) });
                    g.DrawLines(thin, new PointF[] { new(14, 17), new(17, 17), new(17, 14) });
                }
                break;
            case ToolIcon.Scroll:
                g.DrawRectangle(pen, 4, 3, 16, 18);
                g.FillPolygon(brush, new PointF[] { new(12, 7.5f), new(14.5f, 10.5f), new(9.5f, 10.5f) });
                g.FillPolygon(brush, new PointF[] { new(12, 16.5f), new(14.5f, 13.5f), new(9.5f, 13.5f) });
                break;
            case ToolIcon.FixedSize:
                using (var dash = new Pen(color, 2f) { DashPattern = new[] { 1.5f, 1.5f } })
                    g.DrawRectangle(dash, 5, 5, 14, 14);
                foreach (var (x, y) in new[] { (3f, 3f), (17f, 3f), (3f, 17f), (17f, 17f) })
                    g.FillRectangle(brush, x, y, 4, 4);
                break;
            case ToolIcon.List:
                g.DrawLine(pen, 4, 3, 4, 21);
                g.DrawLine(pen, 20, 3, 20, 21);
                g.DrawRectangle(pen, 8, 7, 8, 10);
                g.DrawLine(pen, 8, 3, 16, 3);
                g.DrawLine(pen, 8, 21, 16, 21);
                break;
            case ToolIcon.Menu:
                foreach (var y in new[] { 6f, 12f, 18f })
                {
                    g.FillRectangle(brush, 3, y - 1, 2.5f, 2.5f);
                    g.DrawLine(pen, 8, y, 21, y);
                }
                break;
        }
        g.Restore(state);
    }
}

/// <summary>아이콘 + 글자로 된 실행창 버튼.</summary>
internal sealed class ToolButton : Control
{
    public ToolIcon IconKind { get; }
    public bool Active { get; set; }
    private bool _hover, _pressed;

    public ToolButton(ToolIcon icon, string text)
    {
        IconKind = icon;
        Text = text;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        SetStyle(ControlStyles.Selectable, false);
        Cursor = Cursors.Hand;
        Size = new Size(44, 42);
        Margin = new Padding(0);
        Font = new Font("Malgun Gothic", 7.5f);
        AccessibleName = text;
        AccessibleRole = AccessibleRole.PushButton;
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; _pressed = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _pressed = true; Invalidate(); } base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _pressed = false; Invalidate(); base.OnMouseUp(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? SystemColors.Control);
        var r = ClientRectangle;
        r.Inflate(-1, -1);
        if (Active || _hover || _pressed)
        {
            var c = _pressed ? Color.FromArgb(200, 222, 245) : Active ? Color.FromArgb(214, 232, 250) : Color.FromArgb(232, 240, 250);
            using var b = new SolidBrush(c);
            using var path = RoundRect(r, (int)(6 * DeviceDpi / 96f));
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.FillPath(b, path);
        }

        float iconSize = Height * 0.42f;
        var iconBox = new RectangleF((Width - iconSize) / 2f, Height * 0.10f, iconSize, iconSize);
        IconPainter.Draw(g, IconKind, iconBox, Color.FromArgb(25, 25, 25));

        var textRect = new Rectangle(0, (int)(Height * 0.58f), Width, (int)(Height * 0.40f));
        TextRenderer.DrawText(g, Text, Font, textRect, Color.FromArgb(40, 40, 40),
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }

    private static GraphicsPath RoundRect(Rectangle r, int radius)
    {
        var p = new GraphicsPath();
        int d = radius * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}
