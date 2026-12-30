using System.Runtime.InteropServices;
using static WinCapture.NativeMethods;

namespace WinCapture;

/// <summary>
/// 스크롤 캡처 대기: 마우스 아래 영역에 빨간 테두리를 보여 주고, 커서를 스크롤 모양으로 바꿉니다.
/// Enter → 시작, Esc → 취소. 화면을 덮거나 포커스를 가져가지 않아서 카톡 팝업 같은 창이 닫히지 않습니다.
/// </summary>
internal sealed class ScrollPicker : IDisposable
{
    public event Action<Rectangle, Point> Picked;
    public event Action Cancelled;

    private const int EnterId = 0x7E60, EscId = 0x7E61;
    private readonly BorderForm _border;
    private readonly HintForm _hint;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 40 };
    private readonly Func<Point, bool> _isOwnWindow;
    private WindowFinder _finder;
    private long _finderTime;
    private Rectangle _rect;
    // UI 자동화로 찾은 창 안의 스크롤 영역 (웹페이지 안 스크롤 칸 등)
    private Task<Rectangle> _uiaTask;
    private Point _uiaQueryPt = new(int.MinValue, int.MinValue), _lastPos;
    private Rectangle _uiaRect;
    private long _lastMove, _uiaTime;
    private bool _enterHotkey, _escHotkey, _enterWasDown = true, _escWasDown = true, _done;

    public Rectangle Current => _rect;

    public ScrollPicker(Color color, Func<Point, bool> isOwnWindow)
    {
        _isOwnWindow = isOwnWindow;
        _border = new BorderForm(color);
        _hint = new HintForm();
        _hint.HotkeyPressed += id => { if (id == EnterId) Start(); else if (id == EscId) Cancel(); };
        _timer.Tick += (_, _) => Tick();
    }

    public void Show()
    {
        _hint.Show();
        _enterHotkey = RegisterHotKey(_hint.Handle, EnterId, MOD_NOREPEAT, VK_RETURN);
        _escHotkey = RegisterHotKey(_hint.Handle, EscId, MOD_NOREPEAT, VK_ESCAPE);
        ScrollCursor.Apply();
        Tick();
        _timer.Start();
        Log.Info("스크롤 캡처 대기 (Enter: 시작, Esc: 취소)");
    }

    private void Tick()
    {
        if (_done) return;
        // 단축키가 등록되지 않았으면 키 상태로 확인
        bool enter = IsKeyDown(VK_RETURN), esc = IsKeyDown(VK_ESCAPE);
        if (!_enterHotkey && enter && !_enterWasDown) { Start(); return; }
        if (!_escHotkey && esc && !_escWasDown) { Cancel(); return; }
        _enterWasDown = enter;
        _escWasDown = esc;

        var p = Cursor.Position;
        _hint.MoveNear(p);
        if (_isOwnWindow(p))
        {
            _rect = Rectangle.Empty;
            _border.Hide();
            return;
        }
        long now = Environment.TickCount64;
        if (_finder == null || now - _finderTime > 400)
        {
            _finder = new WindowFinder();
            _finderTime = now;
        }
        var r = _finder.Hit(p, unit: true);
        r.Intersect(ScreenGrabber.VirtualScreen);
        r = Refine(r, p, now);
        if (r.Width < 20 || r.Height < 20) r = Rectangle.Empty;
        if (r != _rect)
        {
            _rect = r;
            if (r.IsEmpty) _border.Hide();
            else _border.ShowAround(r);
        }
        else if (!r.IsEmpty)
        {
            RaiseTopmost(_border.Handle);
        }
        RaiseTopmost(_hint.Handle);
    }

    /// <summary>창 사각형 안에서 UI 자동화로 찾은 더 작은 스크롤 영역이 있으면 그것으로.</summary>
    private Rectangle Refine(Rectangle win, Point p, long now)
    {
        if (p != _lastPos)
        {
            _lastPos = p;
            _lastMove = now;
            if (!_uiaRect.Contains(p)) _uiaRect = Rectangle.Empty;
        }
        if (_uiaTask != null && _uiaTask.IsCompleted)
        {
            var res = _uiaTask.IsCompletedSuccessfully ? _uiaTask.Result : Rectangle.Empty;
            _uiaTask = null;
            _uiaRect = res.Contains(p) ? res : Rectangle.Empty;
        }
        // 마우스가 잠깐 멈추면 백그라운드에서 찾아봄
        // 브라우저는 처음 물어볼 때 내용 정보를 준비하느라 웹페이지 전체만 알려 줄 수 있어서,
        // 못 찾았으면 1초마다 다시 물어봄
        if (_uiaTask == null && now - _lastMove >= 120 &&
            (_uiaQueryPt != p || (_uiaRect.IsEmpty && now - _uiaTime > 1000)))
        {
            _uiaQueryPt = p;
            _uiaTime = now;
            var q = p;
            _uiaTask = Task.Run(() => UiaScroll.Find(q));
        }
        return Pick(win, _uiaRect, p);
    }

    private static Rectangle Pick(Rectangle win, Rectangle uia, Point p)
    {
        if (win.IsEmpty || uia.IsEmpty || !uia.Contains(p)) return win;
        var r = Rectangle.Intersect(uia, win);
        if (r.Width < 40 || r.Height < 40) return win;
        if ((long)r.Width * r.Height >= (long)win.Width * win.Height * 97 / 100) return win;
        return r;
    }

    private void Start()
    {
        if (_done) return;
        // Enter를 누른 위치로 스크롤 영역을 확실히 찾음 (최대 1.5초)
        var p0 = Cursor.Position;
        {
            var t = Task.Run(() => UiaScroll.Find(p0, log: true));
            _uiaRect = t.Wait(1500) ? t.Result : Rectangle.Empty;
            _uiaTask = null;
            _uiaQueryPt = p0;
            _lastPos = p0;
        }
        _finder = null;
        _finderTime = 0;
        Tick(); // 지금 커서 위치로 한 번 더
        if (_rect.IsEmpty) return;
        _done = true;
        var r = _rect;
        Close();
        Picked?.Invoke(r, p0);
    }

    public void Cancel()
    {
        if (_done) return;
        _done = true;
        Close();
        Cancelled?.Invoke();
    }

    private void Close()
    {
        _timer.Stop();
        if (_enterHotkey) UnregisterHotKey(_hint.Handle, EnterId);
        if (_escHotkey) UnregisterHotKey(_hint.Handle, EscId);
        _enterHotkey = _escHotkey = false;
        ScrollCursor.Restore();
        _border.Hide();
        _hint.Hide();
    }

    public void Dispose()
    {
        if (!_done) { _done = true; Close(); }
        _timer.Dispose();
        _border.Dispose();
        _hint.Dispose();
    }

    /// <summary>클릭이 통과하는 투명 창: 빨간 테두리만 그림.</summary>
    private sealed class BorderForm : Form
    {
        private const int Thick = 3;
        private readonly Color _color;

        public BorderForm(Color color)
        {
            _color = color;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.Magenta;
            TransparencyKey = Color.Magenta;
            Text = "윈캡쳐 스크롤 영역";
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= (int)(WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST | WS_EX_TRANSPARENT | WS_EX_LAYERED);
                return cp;
            }
        }

        public void ShowAround(Rectangle r)
        {
            // 테두리는 영역 바깥쪽에 그려서 내용이 가려지지 않게
            var b = Rectangle.Inflate(r, Thick, Thick);
            b.Intersect(ScreenGrabber.VirtualScreen);
            Bounds = b;
            if (!Visible) Show();
            Invalidate();
            RaiseTopmost(Handle);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            using var pen = new Pen(_color, Thick) { Alignment = System.Drawing.Drawing2D.PenAlignment.Inset };
            e.Graphics.DrawRectangle(pen, 0, 0, Width, Height);
        }
    }

    /// <summary>커서 옆 안내 문구. 단축키(Enter/Esc) 메시지도 받음.</summary>
    private sealed class HintForm : Form
    {
        public event Action<int> HotkeyPressed;

        public HintForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.FromArgb(30, 30, 30);
            ForeColor = Color.White;
            Text = "윈캡쳐 스크롤 안내";
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Malgun Gothic", 9.5f, FontStyle.Bold);
            var label = new Label
            {
                AutoSize = true,
                Text = "스크롤 캡처: 찍을 곳에 마우스를 올리고 Enter  (Esc: 취소)",
                Padding = new Padding(8, 6, 8, 6),
                Location = Point.Empty,
            };
            Controls.Add(label);
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= (int)(WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST | WS_EX_TRANSPARENT | WS_EX_LAYERED);
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Opacity = 0.92;
        }

        public void MoveNear(Point p)
        {
            var mon = Screen.FromPoint(p).WorkingArea;
            int x = p.X + 24, y = p.Y + 28;
            if (x + Width > mon.Right) x = p.X - Width - 12;
            if (y + Height > mon.Bottom) y = p.Y - Height - 12;
            var loc = new Point(Math.Max(mon.Left, x), Math.Max(mon.Top, y));
            if (Location != loc) Location = loc;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY) { HotkeyPressed?.Invoke((int)m.WParam); return; }
            base.WndProc(ref m);
        }
    }
}

/// <summary>대기 중 마우스 커서를 스크롤 캡처 모양으로 잠깐 바꿈 (끝나면 원래대로).</summary>
internal static class ScrollCursor
{
    private static readonly uint[] Ids = { 32512 /*기본*/, 32513 /*I빔*/, 32649 /*손*/, 32515 /*십자*/, 32514 /*대기*/, 32650 /*작업중*/ };
    private static IntPtr _cursor;
    private static bool _applied;

    public static void Apply()
    {
        try
        {
            if (_cursor == IntPtr.Zero) _cursor = Create();
            if (_cursor == IntPtr.Zero) return;
            foreach (var id in Ids)
            {
                var copy = CopyIcon(_cursor); // SetSystemCursor가 넘긴 커서를 가져가므로 복사본을 줌
                if (copy != IntPtr.Zero) SetSystemCursor(copy, id);
            }
            _applied = true;
        }
        catch (Exception ex) { Log.Error("커서 변경 실패", ex); }
    }

    public static void Restore()
    {
        if (!_applied) return;
        _applied = false;
        SystemParametersInfo(SPI_SETCURSORS, 0, IntPtr.Zero, 0);
    }

    /// <summary>프로그램이 비정상 종료돼 커서가 남아 있을 수 있으니 시작할 때 원래대로.</summary>
    public static void RestoreAlways() => SystemParametersInfo(SPI_SETCURSORS, 0, IntPtr.Zero, 0);

    private static IntPtr Create()
    {
        int s = 32;
        using var bmp = new Bitmap(s, s, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            // 위·아래 화살표 + 가운데 마우스 모양
            var up = new[] { new PointF(16, 0.5f), new PointF(23, 7.5f), new PointF(9, 7.5f) };
            var down = new[] { new PointF(16, 31.5f), new PointF(23, 24.5f), new PointF(9, 24.5f) };
            using var black = new Pen(Color.Black, 1.5f);
            using var red = new SolidBrush(Color.FromArgb(230, 30, 30));
            g.FillPolygon(red, up); g.DrawPolygon(black, up);
            g.FillPolygon(red, down); g.DrawPolygon(black, down);
            var body = new RectangleF(10, 9.5f, 12, 13);
            using (var path = RoundRect(body, 5))
            {
                g.FillPath(Brushes.White, path);
                g.DrawPath(black, path);
            }
            g.DrawLine(black, 16, 11.5f, 16, 15);
        }
        IntPtr hicon = bmp.GetHicon();
        try
        {
            if (!GetIconInfo(hicon, out var info)) return IntPtr.Zero;
            info.fIcon = false;
            info.xHotspot = 16;
            info.yHotspot = 16;
            var cur = CreateIconIndirect(ref info);
            if (info.hbmMask != IntPtr.Zero) DeleteObject(info.hbmMask);
            if (info.hbmColor != IntPtr.Zero) DeleteObject(info.hbmColor);
            return cur;
        }
        finally { DestroyIcon(hicon); }
    }

    private static System.Drawing.Drawing2D.GraphicsPath RoundRect(RectangleF r, float rad)
    {
        var p = new System.Drawing.Drawing2D.GraphicsPath();
        float d = rad * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ICONINFO { public bool fIcon; public int xHotspot, yHotspot; public IntPtr hbmMask, hbmColor; }
    [DllImport("user32.dll")] private static extern bool GetIconInfo(IntPtr h, out ICONINFO info);
    [DllImport("user32.dll")] private static extern IntPtr CreateIconIndirect(ref ICONINFO info);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr CopyIcon(IntPtr h);
    [DllImport("user32.dll")] private static extern bool SetSystemCursor(IntPtr h, uint id);
    [DllImport("user32.dll")] private static extern bool SystemParametersInfo(uint a, uint b, IntPtr c, uint d);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr h);
    private const uint SPI_SETCURSORS = 0x57;
}
