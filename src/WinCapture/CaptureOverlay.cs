using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using static WinCapture.NativeMethods;

namespace WinCapture;

/// <summary>
/// 화면 전체를 덮는 캡처 오버레이. 캡처 직전의 화면을 정지 화면으로 보여주고
/// 드래그/클릭으로 영역을 고릅니다. 좌표는 모두 오버레이(=정지 화면 비트맵) 기준입니다.
/// </summary>
internal sealed class CaptureOverlay : Form
{
    public event Action<Rectangle> RegionSelected;
    public event Action Cancelled;

    /// <summary>오버레이가 항상 이 창 바로 아래에 있도록 합니다 (실행창을 위에 띄우기 위해).</summary>
    public IntPtr KeepBelow { get; set; }

    public CaptureMode Mode => _mode;

    private const int MagSource = 21;   // 돋보기 원본 픽셀 수
    private const int MagZoom = 6;      // 배율
    private const int MagSize = MagSource * MagZoom;

    private readonly Bitmap _screen;
    private readonly Rectangle _virtual;
    private readonly WindowFinder _finder;
    private readonly Color _guide;

    private IntPtr _dcBright, _dcDim, _hBright, _hDim, _oldBright, _oldDim;
    private CaptureMode _mode;
    private Size _fixedSize;
    private Point _cursor = new(-100, -100);
    private Point _dragStart;
    private bool _mouseDown;
    private bool _dragged;
    private Rectangle _highlight = Rectangle.Empty;
    private bool _finished;

    public CaptureOverlay(Bitmap screen, Rectangle virtualScreen, CaptureMode mode, Size fixedSize, Color guide)
    {
        _screen = screen;
        _virtual = virtualScreen;
        _mode = mode;
        _fixedSize = fixedSize;
        _guide = guide;
        _finder = new WindowFinder();

        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        TopMost = true;
        KeyPreview = true;
        Cursor = Cursors.Cross;
        Text = AppInfo.Name + " 캡처";
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.Opaque, true);
        Bounds = _virtual;

        PrepareDCs();
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= (int)WS_EX_TOOLWINDOW; // Alt+Tab, 작업표시줄에 안 보이게
            return cp;
        }
    }

    private void PrepareDCs()
    {
        using var dim = new Bitmap(_screen.Width, _screen.Height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(dim))
        {
            g.DrawImageUnscaled(_screen, 0, 0);
            using var b = new SolidBrush(Color.FromArgb(110, 0, 0, 0));
            g.FillRectangle(b, 0, 0, dim.Width, dim.Height);
        }
        _hBright = _screen.GetHbitmap();
        _hDim = dim.GetHbitmap();
        _dcBright = CreateCompatibleDC(IntPtr.Zero);
        _dcDim = CreateCompatibleDC(IntPtr.Zero);
        _oldBright = SelectObject(_dcBright, _hBright);
        _oldDim = SelectObject(_dcDim, _hDim);
    }

    private void ReleaseDCs()
    {
        if (_dcBright != IntPtr.Zero) { SelectObject(_dcBright, _oldBright); DeleteDC(_dcBright); _dcBright = IntPtr.Zero; }
        if (_dcDim != IntPtr.Zero) { SelectObject(_dcDim, _oldDim); DeleteDC(_dcDim); _dcDim = IntPtr.Zero; }
        if (_hBright != IntPtr.Zero) { DeleteObject(_hBright); _hBright = IntPtr.Zero; }
        if (_hDim != IntPtr.Zero) { DeleteObject(_hDim); _hDim = IntPtr.Zero; }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        ReleaseDCs();
        base.OnFormClosed(e);
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        Bounds = _virtual;
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (KeepBelow == IntPtr.Zero) ForceForeground(Handle);
        _cursor = PointToClient(Cursor.Position);
        UpdateHighlight();
        Invalidate();
    }

    public void SetMode(CaptureMode mode, Size fixedSize)
    {
        _mode = mode;
        _fixedSize = fixedSize;
        _mouseDown = false;
        _dragged = false;
        _cursor = PointToClient(Cursor.Position);
        UpdateHighlight();
        Invalidate();
    }

    // ───────────────────────── 입력 처리 ─────────────────────────

    private static Rectangle Normalize(Point a, Point b) =>
        Rectangle.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X) + 1, Math.Max(a.Y, b.Y) + 1);

    private Rectangle HitTest(bool unit)
    {
        var screenPt = new Point(_cursor.X + _virtual.X, _cursor.Y + _virtual.Y);
        var r = _finder.Hit(screenPt, unit);
        if (r.IsEmpty) return r;
        r.Offset(-_virtual.X, -_virtual.Y);
        return Rectangle.Intersect(r, ClientRectangle);
    }

    private void UpdateHighlight()
    {
        switch (_mode)
        {
            case CaptureMode.Region:
                _highlight = _mouseDown && _dragged ? Normalize(_dragStart, _cursor) : Rectangle.Empty;
                break;
            case CaptureMode.Window:
                _highlight = HitTest(false);
                break;
            case CaptureMode.Unit:
                _highlight = HitTest(true);
                break;
            case CaptureMode.Scroll:
                _highlight = _mouseDown && _dragged ? Normalize(_dragStart, _cursor) : HitTest(true);
                break;
            case CaptureMode.FixedSize:
            {
                var mon = MonitorClientBounds(_cursor);
                int w = Math.Min(_fixedSize.Width, ClientSize.Width);
                int h = Math.Min(_fixedSize.Height, ClientSize.Height);
                int x = _cursor.X, y = _cursor.Y;
                if (x + w > mon.Right) x = Math.Max(mon.Left, mon.Right - w);
                if (y + h > mon.Bottom) y = Math.Max(mon.Top, mon.Bottom - h);
                _highlight = new Rectangle(x, y, w, h);
                break;
            }
            default:
                _highlight = Rectangle.Empty;
                break;
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        _cursor = e.Location;
        if (e.Button == MouseButtons.Left)
        {
            _mouseDown = true;
            _dragged = false;
            _dragStart = e.Location;
        }
        else if (e.Button == MouseButtons.Right)
        {
            if (_mouseDown) { _mouseDown = false; _dragged = false; UpdateHighlight(); Invalidate(); }
            else Cancel();
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        _cursor = e.Location;
        if (_mouseDown && !_dragged &&
            (Math.Abs(_cursor.X - _dragStart.X) > 3 || Math.Abs(_cursor.Y - _dragStart.Y) > 3))
            _dragged = true;
        UpdateHighlight();
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left || !_mouseDown) return;
        _cursor = e.Location;
        UpdateHighlight();
        bool dragged = _dragged;
        _mouseDown = false;
        _dragged = false;

        switch (_mode)
        {
            case CaptureMode.Region:
                if (dragged && _highlight.Width >= 2 && _highlight.Height >= 2) Finish(_highlight);
                else { _highlight = Rectangle.Empty; Invalidate(); }
                break;
            default:
                if (!_highlight.IsEmpty && _highlight.Width >= 2 && _highlight.Height >= 2) Finish(_highlight);
                break;
        }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Escape:
                Cancel();
                return true;
            case Keys.Enter:
                if (_mode != CaptureMode.Region && !_highlight.IsEmpty) Finish(_highlight);
                return true;
            case Keys.Left: Nudge(-1, 0); return true;
            case Keys.Right: Nudge(1, 0); return true;
            case Keys.Up: Nudge(0, -1); return true;
            case Keys.Down: Nudge(0, 1); return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void Nudge(int dx, int dy)
    {
        var p = Cursor.Position;
        Cursor.Position = new Point(p.X + dx, p.Y + dy);
    }

    private void Finish(Rectangle r)
    {
        if (_finished) return;
        r.Intersect(ClientRectangle);
        if (r.Width < 1 || r.Height < 1) return;
        _finished = true;
        RegionSelected?.Invoke(r);
    }

    public void Cancel()
    {
        if (_finished) return;
        _finished = true;
        Cancelled?.Invoke();
    }

    // ───────────────────────── 그리기 ─────────────────────────

    private Rectangle MonitorClientBounds(Point client)
    {
        var b = Screen.FromPoint(new Point(client.X + _virtual.X, client.Y + _virtual.Y)).Bounds;
        b.Offset(-_virtual.X, -_virtual.Y);
        return b;
    }

    private bool ShowMagnifier => _mode == CaptureMode.Region && ClientRectangle.Contains(_cursor);

    private Rectangle MagnifierRect()
    {
        var mon = MonitorClientBounds(_cursor);
        int total = MagSize + 2 + 44;
        int x = _cursor.X + 22, y = _cursor.Y + 22;
        if (x + MagSize + 2 > mon.Right) x = _cursor.X - 22 - MagSize - 2;
        if (y + total > mon.Bottom) y = _cursor.Y - 22 - total;
        return new Rectangle(x, y, MagSize, MagSize);
    }

    protected override void OnPaintBackground(PaintEventArgs e) { }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var clip = e.ClipRectangle;
        bool mag = ShowMagnifier;
        Rectangle magRect = mag ? MagnifierRect() : Rectangle.Empty;

        IntPtr hdc = g.GetHdc();
        try
        {
            BitBlt(hdc, clip.X, clip.Y, clip.Width, clip.Height, _dcDim, clip.X, clip.Y, SRCCOPY);
            if (!_highlight.IsEmpty)
            {
                var r = Rectangle.Intersect(_highlight, clip);
                if (r.Width > 0 && r.Height > 0)
                    BitBlt(hdc, r.X, r.Y, r.Width, r.Height, _dcBright, r.X, r.Y, SRCCOPY);
            }
            if (mag)
            {
                SetStretchBltMode(hdc, COLORONCOLOR);
                StretchBlt(hdc, magRect.X, magRect.Y, MagSize, MagSize, _dcBright,
                    _cursor.X - MagSource / 2, _cursor.Y - MagSource / 2, MagSource, MagSource, SRCCOPY);
            }
        }
        finally
        {
            g.ReleaseHdc(hdc);
        }

        using var guidePen = new Pen(_guide, 1);

        // 가이드라인 (직접지정)
        if (_mode == CaptureMode.Region && ClientRectangle.Contains(_cursor))
        {
            g.DrawLine(guidePen, 0, _cursor.Y, ClientSize.Width, _cursor.Y);
            g.DrawLine(guidePen, _cursor.X, 0, _cursor.X, ClientSize.Height);
        }

        // 선택 영역 테두리 + 크기 표시
        if (!_highlight.IsEmpty)
        {
            using var border = new Pen(_guide, 2) { Alignment = PenAlignment.Inset };
            g.DrawRectangle(border, _highlight);
            DrawLabel(g, $"{_highlight.Width} x {_highlight.Height}", _highlight);
        }

        if (mag) DrawMagnifierFrame(g, magRect);

        if (_mode == CaptureMode.Scroll)
            DrawHint(g, "스크롤할 영역을 클릭하거나 드래그하세요  ·  Esc 취소");
        else if (_mode == CaptureMode.Window)
            DrawHint(g, "캡처할 창을 클릭하세요  ·  Esc 취소");
        else if (_mode == CaptureMode.Unit)
            DrawHint(g, "캡처할 영역을 클릭하세요  ·  Esc 취소");
        else if (_mode == CaptureMode.FixedSize)
            DrawHint(g, $"{_fixedSize.Width} x {_fixedSize.Height} 크기로 캡처할 위치를 클릭하세요  ·  Esc 취소");
    }

    private static readonly Font LabelFont = new("Malgun Gothic", 9f, FontStyle.Regular, GraphicsUnit.Point);

    private void DrawLabel(Graphics g, string text, Rectangle near)
    {
        var size = TextRenderer.MeasureText(g, text, LabelFont);
        int x = near.X, y = near.Y - size.Height - 4;
        if (y < 0) y = near.Y + 4;
        var box = new Rectangle(x, y, size.Width + 8, size.Height + 2);
        using var bg = new SolidBrush(Color.FromArgb(220, 20, 20, 20));
        g.FillRectangle(bg, box);
        TextRenderer.DrawText(g, text, LabelFont, box, Color.White,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    private void DrawMagnifierFrame(Graphics g, Rectangle m)
    {
        // 십자선
        using (var p = new Pen(Color.FromArgb(200, _guide), MagZoom))
        {
            int cx = m.X + MagSize / 2, cy = m.Y + MagSize / 2;
            g.DrawLine(p, m.X, cy, m.Right, cy);
            g.DrawLine(p, cx, m.Y, cx, m.Bottom);
        }
        using (var center = new Pen(Color.White, 1))
        {
            int c0 = (MagSource / 2) * MagZoom;
            g.DrawRectangle(center, m.X + c0, m.Y + c0, MagZoom, MagZoom);
        }
        g.DrawRectangle(Pens.Black, m.X - 1, m.Y - 1, MagSize + 1, MagSize + 1);
        g.DrawRectangle(Pens.White, m.X - 2, m.Y - 2, MagSize + 3, MagSize + 3);

        // 정보 상자: 색상 코드 + 좌표/크기
        Color c = Color.Black;
        if (_cursor.X >= 0 && _cursor.Y >= 0 && _cursor.X < _screen.Width && _cursor.Y < _screen.Height)
            c = _screen.GetPixel(_cursor.X, _cursor.Y);
        var info = new Rectangle(m.X - 2, m.Bottom + 2, MagSize + 4, 44);
        using (var bg = new SolidBrush(Color.FromArgb(230, 15, 15, 15)))
            g.FillRectangle(bg, info);
        var swatch = new Rectangle(info.X + 6, info.Y + 6, 14, 14);
        using (var sb = new SolidBrush(c)) g.FillRectangle(sb, swatch);
        g.DrawRectangle(Pens.White, swatch);
        string hex = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        TextRenderer.DrawText(g, hex, LabelFont, new Point(swatch.Right + 6, info.Y + 4), Color.White);
        string second = !_highlight.IsEmpty
            ? $"{_highlight.Width} x {_highlight.Height}"
            : $"{_cursor.X + _virtual.X}, {_cursor.Y + _virtual.Y}";
        TextRenderer.DrawText(g, second, LabelFont, new Point(info.X + 6, info.Y + 24), Color.Gainsboro);
    }

    private void DrawHint(Graphics g, string text)
    {
        var mon = MonitorClientBounds(_cursor);
        var size = TextRenderer.MeasureText(g, text, LabelFont);
        var box = new Rectangle(mon.X + (mon.Width - size.Width - 24) / 2, mon.Y + 16, size.Width + 24, size.Height + 12);
        if (box.Contains(_cursor)) box.Y = mon.Bottom - box.Height - 16;
        using var bg = new SolidBrush(Color.FromArgb(220, 20, 20, 20));
        g.FillRectangle(bg, box);
        TextRenderer.DrawText(g, text, LabelFont, box, Color.White,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    // ───────────────────────── 창 메시지 ─────────────────────────

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPOS
    {
        public IntPtr hwnd, hwndInsertAfter;
        public int x, y, cx, cy;
        public uint flags;
    }

    private const int WM_WINDOWPOSCHANGING = 0x0046;
    private const uint SWP_NOZORDER = 0x0004;

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_DPICHANGED) return; // 모니터 DPI가 달라도 크기를 바꾸지 않음
        if (m.Msg == WM_WINDOWPOSCHANGING && KeepBelow != IntPtr.Zero)
        {
            var pos = Marshal.PtrToStructure<WINDOWPOS>(m.LParam);
            if ((pos.flags & SWP_NOZORDER) == 0 && pos.hwndInsertAfter != KeepBelow)
            {
                pos.hwndInsertAfter = KeepBelow;
                Marshal.StructureToPtr(pos, m.LParam, false);
            }
        }
        base.WndProc(ref m);
    }
}
