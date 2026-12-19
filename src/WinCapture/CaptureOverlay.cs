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
    /// <summary>크기지정 박스가 바뀌었을 때 (화면 좌표).</summary>
    public event Action<Rectangle> FixedRectChanged;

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
    private Point _cursor = new(-100, -100);
    private Point _dragStart;
    private bool _mouseDown;
    private bool _dragged;
    private Rectangle _highlight = Rectangle.Empty;
    private bool _finished;
    private bool _noActivate;
    private readonly System.Windows.Forms.Timer _escTimer = new() { Interval = 30 };
    private bool _escWasDown = true;
    private bool _escHotkey;
    private const int EscHotkeyId = 0x7E5C;

    private void ReleaseEscHotkey()
    {
        if (_escHotkey && IsHandleCreated) UnregisterHotKey(Handle, EscHotkeyId);
        _escHotkey = false;
        _escTimer.Stop();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (!Visible) ReleaseEscHotkey();
    }

    // 크기지정 편집 상태
    private enum Zone { None, Move, N, S, E, W, NE, NW, SE, SW }
    private Rectangle _fixedRect;
    private Zone _editZone = Zone.None;
    private Rectangle _editStartRect;
    private Point _editStartMouse;
    private readonly Panel _sizePanel;
    private readonly NumericUpDown _numW, _numH;
    private bool _syncingNumbers;

    public CaptureOverlay(Bitmap screen, Rectangle virtualScreen, CaptureMode mode, Rectangle fixedScreenRect, Color guide)
    {
        _screen = screen;
        _virtual = virtualScreen;
        _mode = mode;
        _guide = guide;
        _finder = new WindowFinder();
        // 크기지정(숫자 입력)을 빼고는 포커스를 가져가지 않음 → 카톡 팝업·메뉴 등이 닫히지 않고,
        // 다른 프로그램에 키 입력이 섞이지 않음
        _noActivate = mode != CaptureMode.FixedSize;
        _escTimer.Tick += (_, _) =>
        {
            bool down = IsKeyDown(VK_ESCAPE);
            if (down && !_escWasDown) Cancel();
            _escWasDown = down;
        };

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

        // 크기지정 박스 초기값: 마지막 위치/크기, 처음이면 커서가 있는 화면 가운데
        var client = new Rectangle(Point.Empty, _virtual.Size);
        if (fixedScreenRect.Width >= 10 && fixedScreenRect.Height >= 10 && fixedScreenRect.X != int.MinValue)
        {
            _fixedRect = fixedScreenRect;
            _fixedRect.Offset(-_virtual.X, -_virtual.Y);
        }
        else
        {
            var mon = Screen.FromPoint(Cursor.Position).Bounds;
            mon.Offset(-_virtual.X, -_virtual.Y);
            int w = Math.Min(Math.Max(10, fixedScreenRect.Width), mon.Width);
            int h = Math.Min(Math.Max(10, fixedScreenRect.Height), mon.Height);
            _fixedRect = new Rectangle(mon.X + (mon.Width - w) / 2, mon.Y + (mon.Height - h) / 2, w, h);
        }
        _fixedRect = ClampRect(_fixedRect, client);

        // 숫자 입력 + [캡처] 버튼 패널
        float k = DeviceDpi / 96f;
        int S(int v) => (int)Math.Round(v * k);
        var font = new Font("Malgun Gothic", 9f);
        _sizePanel = new Panel { BackColor = Color.FromArgb(32, 32, 32), Size = new Size(S(292), S(36)), Visible = false, Cursor = Cursors.Default };
        Label L(string t, int x) => new Label { Text = t, ForeColor = Color.White, AutoSize = true, Font = font, Location = new Point(S(x), S(10)) };
        _numW = new NumericUpDown { Minimum = 10, Maximum = 20000, Font = font, Location = new Point(S(36), S(6)), Width = S(66), TextAlign = HorizontalAlignment.Right };
        _numH = new NumericUpDown { Minimum = 10, Maximum = 20000, Font = font, Location = new Point(S(140), S(6)), Width = S(66), TextAlign = HorizontalAlignment.Right };
        var btn = new Button
        {
            Text = "캡처",
            Font = font,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(0, 103, 192),
            ForeColor = Color.White,
            Location = new Point(S(218), S(5)),
            Size = new Size(S(66), S(26)),
            Cursor = Cursors.Hand,
        };
        btn.FlatAppearance.BorderSize = 0;
        btn.Click += (_, _) => CaptureFixed();
        _sizePanel.Controls.AddRange(new Control[] { L("가로", 6), _numW, L("세로", 110), _numH, btn });
        _numW.ValueChanged += (_, _) => OnNumbersChanged();
        _numH.ValueChanged += (_, _) => OnNumbersChanged();
        Controls.Add(_sizePanel);
        SyncFixedUi();
    }

    /// <summary>현재 크기지정 박스 (화면 좌표).</summary>
    public Rectangle FixedScreenRect => new(_fixedRect.X + _virtual.X, _fixedRect.Y + _virtual.Y, _fixedRect.Width, _fixedRect.Height);

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= (int)WS_EX_TOOLWINDOW; // Alt+Tab, 작업표시줄에 안 보이게
            if (_noActivate) cp.ExStyle |= (int)(WS_EX_NOACTIVATE | WS_EX_TOPMOST);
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

    protected override bool ShowWithoutActivation => _noActivate;

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        ReleaseEscHotkey();
        _escTimer.Dispose();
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
        _escWasDown = IsKeyDown(VK_ESCAPE);
        // 포커스가 없어도 Esc를 확실히 받도록, 캡처 화면이 떠 있는 동안만 Esc를 단축키로 등록
        // (실패하면 키 상태 확인 방식으로 대신함)
        _escHotkey = RegisterHotKey(Handle, EscHotkeyId, 0, VK_ESCAPE);
        if (!_escHotkey) _escTimer.Start();
        if (!_noActivate) ForceForeground(Handle);
        _cursor = PointToClient(Cursor.Position);
        SyncFixedUi();
        UpdateHighlight();
        Invalidate();
    }

    public void SetMode(CaptureMode mode)
    {
        _mode = mode;
        if (mode == CaptureMode.FixedSize && _noActivate)
        {
            // 숫자 입력을 위해 이제부터는 포커스를 받을 수 있게
            _noActivate = false;
            SetNoActivate(Handle, false);
            ForceForeground(Handle);
        }
        _editZone = Zone.None;
        _mouseDown = false;
        _dragged = false;
        _cursor = PointToClient(Cursor.Position);
        SyncFixedUi();
        UpdateHighlight();
        Invalidate();
    }

    // ───────────────────────── 크기지정 박스 ─────────────────────────

    private static Rectangle ClampRect(Rectangle r, Rectangle bounds)
    {
        int w = Math.Clamp(r.Width, 10, bounds.Width);
        int h = Math.Clamp(r.Height, 10, bounds.Height);
        int x = Math.Clamp(r.X, bounds.Left, bounds.Right - w);
        int y = Math.Clamp(r.Y, bounds.Top, bounds.Bottom - h);
        return new Rectangle(x, y, w, h);
    }

    private void SyncFixedUi()
    {
        if (_sizePanel == null) return;
        bool show = _mode == CaptureMode.FixedSize;
        _syncingNumbers = true;
        _numW.Value = Math.Clamp(_fixedRect.Width, 10, 20000);
        _numH.Value = Math.Clamp(_fixedRect.Height, 10, 20000);
        _syncingNumbers = false;

        // 패널은 박스 아래 오른쪽 → 안 되면 위 → 안 되면 박스 안쪽
        var mon = MonitorClientBounds(new Point(_fixedRect.Right - 1, _fixedRect.Bottom - 1));
        var p = new Point(_fixedRect.Right - _sizePanel.Width, _fixedRect.Bottom + 6);
        if (p.Y + _sizePanel.Height > mon.Bottom) p.Y = _fixedRect.Top - _sizePanel.Height - 6;
        if (p.Y < mon.Top) p.Y = _fixedRect.Bottom - _sizePanel.Height - 6;
        p.X = Math.Clamp(p.X, mon.Left, Math.Max(mon.Left, mon.Right - _sizePanel.Width));
        _sizePanel.Location = p;
        _sizePanel.Visible = show;
    }

    private void OnNumbersChanged()
    {
        if (_syncingNumbers) return;
        var r = new Rectangle(_fixedRect.Location, new Size((int)_numW.Value, (int)_numH.Value));
        SetFixedRect(r, fromNumbers: true);
    }

    private void SetFixedRect(Rectangle r, bool fromNumbers = false)
    {
        r = ClampRect(r, ClientRectangle);
        if (r == _fixedRect) return;
        _fixedRect = r;
        if (fromNumbers)
        {
            // 입력 중인 숫자 상자는 건드리지 않고 위치만 맞춤
            var keep = _syncingNumbers;
            _syncingNumbers = true;
            SyncFixedUi();
            _syncingNumbers = keep;
        }
        else SyncFixedUi();
        UpdateHighlight();
        Invalidate();
        FixedRectChanged?.Invoke(FixedScreenRect);
    }

    private void CaptureFixed()
    {
        // 숫자 상자에 입력 중인 값을 먼저 반영
        _ = _numW.Value;
        _ = _numH.Value;
        Finish(_fixedRect);
    }

    private Zone ZoneAt(Point p)
    {
        var r = _fixedRect;
        int g = Math.Max(6, (int)(7 * DeviceDpi / 96f));
        bool inX = p.X >= r.Left - g && p.X <= r.Right + g;
        bool inY = p.Y >= r.Top - g && p.Y <= r.Bottom + g;
        if (!inX || !inY) return Zone.None;
        bool l = Math.Abs(p.X - r.Left) <= g, rt = Math.Abs(p.X - r.Right) <= g;
        bool t = Math.Abs(p.Y - r.Top) <= g, b = Math.Abs(p.Y - r.Bottom) <= g;
        if (t && l) return Zone.NW;
        if (t && rt) return Zone.NE;
        if (b && l) return Zone.SW;
        if (b && rt) return Zone.SE;
        if (t) return Zone.N;
        if (b) return Zone.S;
        if (l) return Zone.W;
        if (rt) return Zone.E;
        return r.Contains(p) ? Zone.Move : Zone.None;
    }

    private static Cursor CursorFor(Zone z) => z switch
    {
        Zone.Move => Cursors.SizeAll,
        Zone.N or Zone.S => Cursors.SizeNS,
        Zone.E or Zone.W => Cursors.SizeWE,
        Zone.NW or Zone.SE => Cursors.SizeNWSE,
        Zone.NE or Zone.SW => Cursors.SizeNESW,
        _ => Cursors.Cross,
    };

    private Rectangle ResizeFrom(Rectangle r, Zone z, int dx, int dy)
    {
        int l = r.Left, t = r.Top, rt = r.Right, b = r.Bottom;
        switch (z)
        {
            case Zone.Move: return ClampRect(new Rectangle(l + dx, t + dy, r.Width, r.Height), ClientRectangle);
            case Zone.N: t += dy; break;
            case Zone.S: b += dy; break;
            case Zone.W: l += dx; break;
            case Zone.E: rt += dx; break;
            case Zone.NW: l += dx; t += dy; break;
            case Zone.NE: rt += dx; t += dy; break;
            case Zone.SW: l += dx; b += dy; break;
            case Zone.SE: rt += dx; b += dy; break;
        }
        if (rt - l < 10) { if (z is Zone.W or Zone.NW or Zone.SW) l = rt - 10; else rt = l + 10; }
        if (b - t < 10) { if (z is Zone.N or Zone.NW or Zone.NE) t = b - 10; else b = t + 10; }
        var c = ClientRectangle;
        l = Math.Max(l, c.Left); t = Math.Max(t, c.Top); rt = Math.Min(rt, c.Right); b = Math.Min(b, c.Bottom);
        return Rectangle.FromLTRB(l, t, rt, b);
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
                _highlight = _fixedRect;
                break;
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
            if (_mode == CaptureMode.FixedSize)
            {
                ActiveControl = null;
                if (!_noActivate) Focus();
                _editZone = ZoneAt(e.Location);
                _editStartRect = _fixedRect;
                _editStartMouse = e.Location;
            }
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

        if (_mode == CaptureMode.FixedSize)
        {
            if (!_mouseDown)
            {
                Cursor = CursorFor(ZoneAt(e.Location));
                return;
            }
            if (_editZone == Zone.None)
            {
                // 박스 밖에서 드래그하면 새 박스를 그림
                if (_dragged) SetFixedRect(Normalize(_dragStart, _cursor));
            }
            else
            {
                SetFixedRect(ResizeFrom(_editStartRect, _editZone, e.X - _editStartMouse.X, e.Y - _editStartMouse.Y));
            }
            return;
        }

        UpdateHighlight();
        Invalidate();
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (_mode == CaptureMode.FixedSize && e.Button == MouseButtons.Left && _fixedRect.Contains(e.Location))
            CaptureFixed();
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
            case CaptureMode.FixedSize:
                _editZone = Zone.None;
                break;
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
        bool inNumber = _mode == CaptureMode.FixedSize && (_numW.ContainsFocus || _numH.ContainsFocus);
        switch (keyData)
        {
            case Keys.Escape:
                Cancel();
                return true;
            case Keys.Enter:
                if (_mode == CaptureMode.FixedSize) CaptureFixed();
                else if (_mode != CaptureMode.Region && !_highlight.IsEmpty) Finish(_highlight);
                return true;
            case Keys.Left or Keys.Right or Keys.Up or Keys.Down when inNumber:
                break; // 숫자 상자에서는 값 올리기/내리기
            case Keys.Left: Arrow(-1, 0); return true;
            case Keys.Right: Arrow(1, 0); return true;
            case Keys.Up: Arrow(0, -1); return true;
            case Keys.Down: Arrow(0, 1); return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void Arrow(int dx, int dy)
    {
        if (_mode == CaptureMode.FixedSize) SetFixedRect(new Rectangle(_fixedRect.X + dx, _fixedRect.Y + dy, _fixedRect.Width, _fixedRect.Height));
        else Nudge(dx, dy);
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
        ReleaseEscHotkey();
        RegionSelected?.Invoke(r);
    }

    public void Cancel()
    {
        if (_finished) return;
        _finished = true;
        ReleaseEscHotkey();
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

        if (_mode == CaptureMode.FixedSize)
        {
            int hs = Math.Max(6, (int)(7 * DeviceDpi / 96f));
            using var hb = new SolidBrush(_guide);
            var r = _fixedRect;
            foreach (var (x, y) in new[] { (r.Left, r.Top), (r.Left + r.Width / 2, r.Top), (r.Right, r.Top),
                                           (r.Left, r.Top + r.Height / 2), (r.Right, r.Top + r.Height / 2),
                                           (r.Left, r.Bottom), (r.Left + r.Width / 2, r.Bottom), (r.Right, r.Bottom) })
            {
                var hr = new Rectangle(x - hs / 2, y - hs / 2, hs, hs);
                g.FillRectangle(Brushes.White, hr);
                g.FillRectangle(hb, Rectangle.Inflate(hr, -1, -1));
            }
        }

        if (mag) DrawMagnifierFrame(g, magRect);

        if (_mode == CaptureMode.Scroll)
            DrawHint(g, "스크롤할 영역을 클릭하거나 드래그하세요  ·  Esc 취소");
        else if (_mode == CaptureMode.Window)
            DrawHint(g, "캡처할 창을 클릭하세요  ·  Esc 취소");
        else if (_mode == CaptureMode.Unit)
            DrawHint(g, "캡처할 영역을 클릭하세요  ·  Esc 취소");
        else if (_mode == CaptureMode.FixedSize)
            DrawHint(g, "박스를 드래그해서 위치·크기 조절  ·  Enter / 더블클릭 / [캡처]로 캡처  ·  Esc 취소");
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
        // 실행창(왼쪽 위)에 가리지 않게 화면 아래쪽 가운데에 표시
        var wa = Screen.FromPoint(new Point(_cursor.X + _virtual.X, _cursor.Y + _virtual.Y)).WorkingArea;
        wa.Offset(-_virtual.X, -_virtual.Y);
        var box = new Rectangle(mon.X + (mon.Width - size.Width - 24) / 2, wa.Bottom - size.Height - 12 - 16, size.Width + 24, size.Height + 12);
        if (box.Contains(_cursor) || box.IntersectsWith(_highlight)) box.Y = mon.Y + 16;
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
        if (m.Msg == WM_HOTKEY && (int)m.WParam == EscHotkeyId)
        {
            Cancel();
            return;
        }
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
