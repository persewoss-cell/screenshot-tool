using System.Drawing.Imaging;
using static WinCapture.NativeMethods;

namespace WinCapture;

/// <summary>
/// 스크롤 캡처: 선택한 영역 위에서 마우스 휠을 자동으로 굴리며 화면을 여러 장 찍고,
/// 겹치는 부분을 찾아 한 장의 긴 이미지로 이어 붙입니다.
/// </summary>
internal static class ScrollCapture
{
    private const int MaxSteps = 2000;
    private const long MaxPixels = 80_000_000; // 결과 이미지 최대 크기 (가로 400px면 높이 10만 px까지)
    private const int MaxHeightCap = 100000;
    private const int IgnoreRightPx = 24; // 스크롤바 영역은 비교에서 제외
    private const int Buckets = 64;       // 한 줄을 64칸으로 나눠 밝기 평균으로 비교
    private const int Tolerance = 6;      // 칸별 밝기 차이 허용치 (글자 번짐 등)

    /// <param name="wheelAt">휠을 굴릴 위치 (사용자가 가리킨 곳). 없으면 영역 가운데.</param>
    public static async Task<Bitmap> RunAsync(Rectangle area, Point? wheelAt = null)
    {
        _stopRequested = false;
        using var status = new ScrollStatusForm(area);
        status.ShowStatus();

        GetCursorPos(out var oldCursor);
        try
        {
            return await Task.Run(() => CaptureLoop(area, status, wheelAt));
        }
        finally
        {
            SetCursorPos(oldCursor.X, oldCursor.Y);
            status.Close();
        }
    }

    /// <summary>한 장의 화면과 각 줄의 특징값.</summary>
    private sealed class Frame : IDisposable
    {
        public Bitmap Bmp;
        public byte[] Sig;      // 줄마다 Buckets개 밝기
        public bool[] Uniform;  // 한 가지 색으로만 된 줄
        public ulong[] Hash;    // 완전히 같은지 빠르게 확인용
        public int H => Bmp.Height;
        public void Dispose() => Bmp?.Dispose();
    }

    private static volatile bool _stopRequested;

    /// <summary>Esc(전역 단축키로도 받음) 또는 오른쪽 버튼 → 멈춤. 한 번 눌리면 계속 멈춤 상태.</summary>
    private static bool Stop()
    {
        if (!_stopRequested && (IsKeyDown(VK_ESCAPE) || IsKeyDown(VK_RBUTTON))) _stopRequested = true;
        return _stopRequested;
    }

    /// <summary>기다리는 동안에도 Esc를 바로 알아챔.</summary>
    private static void Nap(int ms)
    {
        long end = Environment.TickCount64 + ms;
        while (!Stop())
        {
            long left = end - Environment.TickCount64;
            if (left <= 0) return;
            Thread.Sleep((int)Math.Min(20, left));
        }
    }

    private static Bitmap CaptureLoop(Rectangle area, ScrollStatusForm status, Point? wheelAt)
    {
        // 단축키(Ctrl·Shift 등)에서 손을 뗄 때까지 기다림: 누른 채로 휠이 돌면 확대/가로 스크롤이 됨
        for (int i = 0; i < 100 && (IsKeyDown(VK_CONTROL) || IsKeyDown(VK_SHIFT) || IsKeyDown(VK_MENU) ||
                                    IsKeyDown(VK_LWIN) || IsKeyDown(VK_RWIN)); i++)
            Thread.Sleep(30);

        // 사용자가 가리킨 곳에서 휠을 굴림: 웹페이지처럼 창 하나에 스크롤 칸이 여러 개면 그 칸만 움직이고,
        // 움직이는 부분만 잘라 내므로 가리킨 칸만 찍힘
        var center = wheelAt is Point wa && area.Contains(wa) ? wa : new Point(area.X + area.Width / 2, area.Y + area.Height / 2);
        SetCursorPos(center.X, center.Y);
        Thread.Sleep(150);
        // 카톡 목록처럼 마우스가 올라간 줄이 회색으로 바뀌는 화면이 있어서, 휠을 굴릴 때만 커서를 올리고
        // 찍을 때는 영역 밖으로 비켜 둠
        Point? park = ParkPoint(area);
        int skipY = park == null ? center.Y - area.Y : -1;
        if (park is Point pk0) { SetCursorPos(pk0.X, pk0.Y); Thread.Sleep(250); }
        {
            var under = WindowFromPoint(new POINT { X = center.X, Y = center.Y });
            var sb = new System.Text.StringBuilder(256);
            GetClassName(under, sb, 256);
            Log.Info($"스크롤 캡처 시작: 영역 {area}, 커서 아래 창 {sb}");
        }

        var pieces = new List<Bitmap>();   // 결과 이미지 조각 (위에서부터)
        var first = Grab(area);
        Frame last = first;
        int header = -1, footer = 0;       // 움직이지 않는 머리글/바닥글 높이 (첫 스크롤에서 결정)
        int pxPerNotch = 0;
        int total = 0;
        int noMove = 0;
        int maxHeight = MaxHeightCap;
        int lastNotches = 1;
        int settleMs = 0;                  // 사진이 늦게 뜨는 화면이면 스크롤 뒤 이만큼 더 기다림
        Rectangle lastPieceSrc = Rectangle.Empty; // 마지막 조각을 last 화면의 어디서 잘랐는지

        void Wheel(int delta)
        {
            SetCursorPos(center.X, center.Y);
            Thread.Sleep(15);
            SendWheel(delta);
            if (park is Point pk) { Thread.Sleep(40); SetCursorPos(pk.X, pk.Y); }
        }

        Frame Settle(Frame f)
        {
            if (f == null || settleMs <= 0) return f;
            Nap(settleMs);
            for (int i = 0; i < 10; i++)
            {
                var g = Grab(area);
                if (SameFrame(f, g)) { g.Dispose(); break; }
                f.Dispose();
                f = g;
                Nap(200);
                if (Stop()) break;
            }
            return f;
        }

        try
        {
            for (int step = 0; step < MaxSteps && total < maxHeight; step++)
            {
                if (Stop()) break;

                // 처음엔 한 칸만 굴려서 한 칸에 몇 픽셀 움직이는지 잼
                int notches = 1;
                if (pxPerNotch > 0)
                {
                    int middle = last.H - Math.Max(0, header) - footer;
                    notches = Math.Clamp((int)(middle * 0.5 / pxPerNotch), 1, 10);
                    // 한꺼번에 많이 굴리면 더 빨리 움직이는(가속) 프로그램이 있어서 한 칸씩 늘려 감
                    notches = Math.Min(notches, lastNotches + 1);
                }
                lastNotches = notches;
                Wheel(-120 * notches);

                var cur = Settle(WaitStable(area, last));
                if (cur == null) break; // Esc

                if (SameFrame(last, cur))
                {
                    Log.Info($"스크롤 캡처: step {step} 휠 {notches}칸 → 화면 변화 없음");
                    cur.Dispose();
                    if (++noMove >= 3) break; // 끝까지 내려감
                    Nap(400 * noMove); // 목록을 더 불러오는 중일 수 있어 잠깐 기다림
                    continue;
                }
                noMove = 0;

                if (header < 0)
                {
                    // 양옆 메뉴·패널처럼 움직이지 않는 세로 영역은 빼고, 움직이는 부분만 사용
                    var band = MovingColumns(first.Bmp, cur.Bmp);
                    if (band.Width > 20 && band.Width < first.Bmp.Width - 8)
                    {
                        var nf = Recrop(first, band);
                        var nc = Recrop(cur, band);
                        first.Dispose();
                        cur.Dispose();
                        first = nf;
                        last = nf;
                        cur = nc;
                        area = new Rectangle(area.X + band.X, area.Y, band.Width, area.Height);
                        Log.Info($"스크롤 캡처: 움직이는 세로 영역만 사용 x={band.X}, 너비 {band.Width}");
                    }
                    maxHeight = (int)Math.Min(MaxHeightCap, MaxPixels / Math.Max(1, first.Bmp.Width));
                    (header, footer) = FindStatic(last, cur);
                    // 첫 화면은 바닥글 위까지 넣음 (바닥글은 마지막에 한 번만)
                    lastPieceSrc = new Rectangle(0, 0, first.Bmp.Width, first.H - footer);
                    pieces.Add(ScreenGrabber.Crop(first.Bmp, lastPieceSrc));
                    total = first.H - footer;
                    Log.Info($"스크롤 캡처: 영역 {area}, 머리글 {header}px, 바닥글 {footer}px");
                }

                int dy = FindShift(last, cur, header, last.H - footer, skipY);
                if (dy <= 0 && !Stop())
                {
                    // 카톡 프로필 사진처럼 늦게 뜨는 화면이거나 너무 많이 움직임:
                    // 한 칸씩 되돌아가며 앞 화면과 이어지는 곳을 찾음. 앞 화면 위치에 오면 (사진이 다 뜬) 그 화면으로
                    // 다시 찍어 마지막 조각을 바꾸고 계속. 이후로는 스크롤마다 사진이 뜰 때까지 조금 더 기다림.
                    Log.Info($"스크롤 캡처: step {step} 이어지는 위치를 못 찾아 한 칸씩 되돌아가며 찾음");
                    settleMs = 700;
                    int dir = 120; // 위로
                    bool refreshed = false;
                    for (int k = 0; k < notches + 6 && !Stop(); k++)
                    {
                        Wheel(dir);
                        var x = Settle(WaitStable(area, cur));
                        if (x == null) break;
                        cur.Dispose();
                        cur = x;
                        if (SamePosition(last, cur, header, cur.H - footer))
                        {
                            pieces[^1].Dispose();
                            pieces[^1] = ScreenGrabber.Crop(cur.Bmp, lastPieceSrc);
                            if (ReferenceEquals(last, first)) { first.Dispose(); first = cur; }
                            else last.Dispose();
                            last = cur;
                            refreshed = true;
                            Log.Info("스크롤 캡처: 앞 화면을 다시 찍어 이어서 계속");
                            break;
                        }
                        dy = FindShift(last, cur, header, last.H - footer, skipY);
                        if (dy > 0) break;
                        if (FindShift(cur, last, header, last.H - footer, skipY) > 0) dir = -120; // 너무 올라감 → 아래로
                    }
                    if (refreshed)
                    {
                        lastNotches = 1;
                        continue;
                    }
                }
                if (dy <= 0)
                {
                    Log.Info($"스크롤 캡처: 이어지는 위치를 찾지 못해 멈춤 (step {step})");
                    cur.Dispose();
                    break;
                }
                // 프로그램에 따라 휠이 가속되거나 앞의 스크롤이 겹쳐 더 많이 움직일 때가 있어서, 가장 많이 움직인 값 기준으로
                // 다음 휠 칸 수를 정함 (화면보다 많이 넘어가 이어 붙일 곳을 잃지 않게)
                // 크게 움직였던 값은 천천히 잊음 (한 번 튄 값 때문에 계속 느려지지 않게)
                pxPerNotch = Math.Max(pxPerNotch * 85 / 100, Math.Max(1, dy / notches));
                Log.Info($"스크롤 캡처: step {step} 휠 {notches}칸 → {dy}px 이동");

                int take = Math.Min(dy, maxHeight - total);
                int bottom = cur.H - footer;
                lastPieceSrc = new Rectangle(0, bottom - dy, cur.Bmp.Width, take);
                pieces.Add(ScreenGrabber.Crop(cur.Bmp, lastPieceSrc));
                total += take;

                if (!ReferenceEquals(last, first)) last.Dispose();
                last = cur;
                status.SetText($"스크롤 캡처 중... {total}px  (Esc: 멈추기)");
            }

            if (total >= maxHeight) Log.Info($"스크롤 캡처: 최대 길이 {maxHeight}px 에 도달해 멈춤");
            if (header < 0)
            {
                // 한 번도 스크롤되지 않음: 보이는 화면만
                pieces.Add(ScreenGrabber.Crop(first.Bmp, new Rectangle(0, 0, first.Bmp.Width, first.H)));
                total = first.H;
                Log.Info("스크롤 캡처: 스크롤되지 않아 보이는 화면만 저장");
            }
            else if (footer > 0)
            {
                pieces.Add(ScreenGrabber.Crop(last.Bmp, new Rectangle(0, last.H - footer, last.Bmp.Width, footer)));
                total += footer;
            }

            var result = new Bitmap(area.Width, Math.Max(1, total), PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(result))
            {
                int y = 0;
                foreach (var p in pieces)
                {
                    if (p == null) continue;
                    g.DrawImageUnscaled(p, 0, y);
                    y += p.Height;
                }
            }
            return result;
        }
        finally
        {
            foreach (var p in pieces) p?.Dispose();
            if (!ReferenceEquals(last, first)) last.Dispose();
            first.Dispose();
        }
    }

    /// <summary>부드러운 스크롤이 멈출 때까지 기다렸다가 찍습니다.</summary>
    private static Frame WaitStable(Rectangle area, Frame before)
    {
        Nap(120);
        var a = Grab(area);
        for (int i = 0; i < 15; i++) // 최대 약 1.5초
        {
            if (Stop()) { a.Dispose(); return null; }
            Nap(100);
            if (Stop()) { a.Dispose(); return null; }
            var b = Grab(area);
            bool stable = SameFrame(a, b);
            a.Dispose();
            a = b;
            // 화면이 멈췄고, 바뀌었거나(스크롤됨) 충분히 기다렸으면
            if (stable && (!SameFrame(before, a) || i >= 3)) break;
        }
        return a;
    }

    /// <summary>두 화면이 같은 스크롤 위치인지 (늦게 뜬 사진 때문에 일부 줄은 달라도 됨).</summary>
    private static bool SamePosition(Frame a, Frame b, int top, int bottom)
    {
        int compared = 0, same = 0;
        for (int y = Math.Max(0, top); y < Math.Min(bottom, Math.Min(a.H, b.H)); y++)
        {
            if (a.Uniform[y] && b.Uniform[y]) continue;
            compared++;
            if (a.Hash[y] == b.Hash[y]) same++;
        }
        return compared > 0 && same >= compared * 3 / 10;
    }

    private static Frame Recrop(Frame f, Rectangle band)
    {
        var nf = new Frame { Bmp = ScreenGrabber.Crop(f.Bmp, new Rectangle(band.X, 0, band.Width, f.H)) };
        Describe(nf);
        return nf;
    }

    /// <summary>
    /// 두 화면에서 바뀐 픽셀이 있는 가로 범위 (= 스크롤로 움직이는 부분).
    /// 양옆의 같은 배경색 여백은 포함하고, 색이 다른 메뉴·패널은 뺍니다.
    /// </summary>
    private static unsafe Rectangle MovingColumns(Bitmap a, Bitmap b)
    {
        int w = Math.Min(a.Width, b.Width), h = Math.Min(a.Height, b.Height);
        var da = a.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var db = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            uint Px(BitmapData d, int x, int y) => ((uint*)((byte*)d.Scan0 + (long)y * d.Stride))[x] & 0xFFFFFF;
            int x0 = w, x1 = -1;
            for (int y = 0; y < h; y++)
            {
                uint* ra = (uint*)((byte*)da.Scan0 + (long)y * da.Stride);
                uint* rb = (uint*)((byte*)db.Scan0 + (long)y * db.Stride);
                for (int x = 0; x < w; x++)
                {
                    if (((ra[x] ^ rb[x]) & 0xFFFFFF) == 0) continue;
                    if (x < x0) x0 = x;
                    if (x > x1) x1 = x;
                }
            }
            if (x1 < x0) return new Rectangle(0, 0, w, h);

            // 움직이는 부분의 바탕색 (가장 많은 색)
            var count = new Dictionary<uint, int>();
            for (int y = 0; y < h; y += 3)
                for (int x = x0; x <= x1; x += 3)
                {
                    uint c = Px(da, x, y);
                    count[c] = count.TryGetValue(c, out int n) ? n + 1 : 1;
                }
            uint bg = count.MaxBy(kv => kv.Value).Key;

            // 내용 옆 여백(대부분 바탕색인 세로줄)까지 넓힘. 고정 머리글 같은 줄이 있어도 60% 이상이면 여백으로 봄.
            bool Margin(int x)
            {
                int same = 0, all = 0;
                for (int y = 0; y < h; y += 2, all++)
                    if (Px(da, x, y) == bg) same++;
                return same >= all * 6 / 10;
            }
            while (x0 > 0 && Margin(x0 - 1)) x0--;
            while (x1 < w - 1 && Margin(x1 + 1)) x1++;
            return new Rectangle(x0, 0, x1 - x0 + 1, h);
        }
        finally
        {
            a.UnlockBits(da);
            b.UnlockBits(db);
        }
    }

    private static Frame Grab(Rectangle area)
    {
        var f = new Frame { Bmp = ScreenGrabber.Grab(area) };
        Describe(f);
        return f;
    }

    private static unsafe void Describe(Frame f)
    {
        var bmp = f.Bmp;
        int w = bmp.Width > IgnoreRightPx * 3 ? bmp.Width - IgnoreRightPx : bmp.Width;
        int h = bmp.Height;
        f.Sig = new byte[h * Buckets];
        f.Uniform = new bool[h];
        f.Hash = new ulong[h];
        var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var sums = new int[Buckets];
            var counts = new int[Buckets];
            for (int x = 0; x < w; x++) counts[x * Buckets / w]++;
            for (int y = 0; y < h; y++)
            {
                uint* row = (uint*)((byte*)data.Scan0 + (long)y * data.Stride);
                Array.Clear(sums);
                ulong hash = 1469598103934665603UL;
                uint firstPx = row[0] & 0xFFFFFF;
                bool same = true;
                for (int x = 0; x < w; x++)
                {
                    uint px = row[x] & 0xFFFFFF;
                    if (px != firstPx) same = false;
                    hash = (hash ^ px) * 1099511628211UL;
                    int lum = (int)(((px >> 16) & 0xFF) * 299 + ((px >> 8) & 0xFF) * 587 + (px & 0xFF) * 114) / 1000;
                    sums[x * Buckets / w] += lum;
                }
                int o = y * Buckets;
                for (int b = 0; b < Buckets; b++) f.Sig[o + b] = (byte)(counts[b] > 0 ? sums[b] / counts[b] : 0);
                f.Uniform[y] = same;
                f.Hash[y] = hash;
            }
        }
        finally
        {
            bmp.UnlockBits(data);
        }
    }

    private static bool RowEq(Frame a, int ya, Frame b, int yb, int maxBad = 0)
    {
        if (a.Hash[ya] == b.Hash[yb]) return true;
        int oa = ya * Buckets, ob = yb * Buckets, bad = 0;
        for (int i = 0; i < Buckets; i++)
            if (Math.Abs(a.Sig[oa + i] - b.Sig[ob + i]) > Tolerance && ++bad > maxBad) return false;
        return true;
    }

    private static bool SameFrame(Frame a, Frame b)
    {
        int h = Math.Min(a.H, b.H), diff = 0;
        for (int y = 0; y < h; y++)
            if (a.Hash[y] != b.Hash[y] && ++diff > 2) return false;
        return true;
    }

    /// <summary>스크롤해도 제자리에 있는 위쪽/아래쪽 줄 수 (고정 메뉴바, 입력창 등).</summary>
    private static (int header, int footer) FindStatic(Frame a, Frame b)
    {
        int h = Math.Min(a.H, b.H);
        int max = (int)(h * 0.4);
        int top = 0;
        while (top < max && RowEq(a, top, b, top)) top++;
        int bottom = 0;
        while (bottom < max && RowEq(a, h - 1 - bottom, b, h - 1 - bottom)) bottom++;
        return (top, bottom);
    }

    /// <summary>
    /// [top, bottom) 영역에서 내용이 위로 몇 픽셀 올라갔는지 찾습니다. 못 찾으면 0.
    /// </summary>
    /// <summary>캡처 영역 바로 바깥의 화면 안쪽 점 (없으면 null).</summary>
    private static Point? ParkPoint(Rectangle area)
    {
        var vs = ScreenGrabber.VirtualScreen;
        int cx = area.X + area.Width / 2, cy = area.Y + area.Height / 2;
        foreach (var p in new[] { new Point(area.Right + 30, cy), new Point(area.Left - 30, cy),
                                  new Point(cx, area.Bottom + 30), new Point(cx, area.Top - 30) })
            if (vs.Contains(p) && Screen.AllScreens.Any(sc => sc.Bounds.Contains(p))) return p;
        return null;
    }

    private static int FindShift(Frame prev, Frame cur, int top, int bottom, int skipY = -1, int maxBad = 0, double minScore = 0.8)
    {
        const int SkipBand = 90; // 커서를 못 비켰을 때: 커서 줄 근처(마우스 올림 강조)는 비교하지 않음
        int region = bottom - top;
        if (region < 16) return 0;
        int bestDy = 0, bestMatches = 0;
        double bestScore = 0;
        for (int dy = 1; dy <= region - 8; dy++)
        {
            int compared = 0, matches = 0;
            for (int y = top; y < bottom - dy; y++)
            {
                if (cur.Uniform[y] && prev.Uniform[y + dy]) continue;
                if (skipY >= 0 && (Math.Abs(y - skipY) < SkipBand || Math.Abs(y + dy - skipY) < SkipBand)) continue;
                compared++;
                if (RowEq(prev, y + dy, cur, y, maxBad)) matches++;
            }
            if (compared < 6) continue;
            double score = (double)matches / compared;
            if (score > bestScore + 0.0001 || (Math.Abs(score - bestScore) <= 0.0001 && matches > bestMatches))
            {
                bestScore = score;
                bestDy = dy;
                bestMatches = matches;
            }
        }
        return bestScore >= minScore && bestMatches >= 5 ? bestDy : 0;
    }

    /// <summary>캡처 영역 밖에 띄우는 작은 안내창.</summary>
    private sealed class ScrollStatusForm : Form
    {
        private readonly Label _label;
        private readonly Rectangle _area;

        public ScrollStatusForm(Rectangle area)
        {
            _area = area;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.FromArgb(30, 30, 30);
            AutoScaleMode = AutoScaleMode.Dpi;
            Size = new Size(320, 34);
            _label = new Label
            {
                Dock = DockStyle.Fill,
                ForeColor = Color.White,
                TextAlign = ContentAlignment.MiddleCenter,
                Text = "스크롤 캡처 중...  (Esc: 멈추기)",
            };
            Controls.Add(_label);
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= (int)(WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT);
                return cp;
            }
        }

        private const int EscId = 0x7E62;
        private bool _escHotkey;

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY && (int)m.WParam == EscId) { _stopRequested = true; return; }
            base.WndProc(ref m);
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            if (_escHotkey) UnregisterHotKey(Handle, EscId);
            _escHotkey = false;
            base.OnHandleDestroyed(e);
        }

        public void ShowStatus()
        {
            // 브라우저가 Esc를 먼저 가져가거나 짧게 눌러도 놓치지 않게 Esc를 잠깐 전역 단축키로 받음
            CreateHandle();
            _escHotkey = RegisterHotKey(Handle, EscId, 0, VK_ESCAPE);
            var mon = Screen.FromRectangle(_area).Bounds;
            var candidates = new[]
            {
                new Point(_area.X + (_area.Width - Width) / 2, _area.Bottom + 8),
                new Point(_area.X + (_area.Width - Width) / 2, _area.Top - Height - 8),
                new Point(mon.Right - Width - 8, mon.Bottom - Height - 56),
                new Point(mon.Left + 8, mon.Top + 8),
            };
            foreach (var p in candidates)
            {
                var r = new Rectangle(p, Size);
                if (mon.Contains(r) && !r.IntersectsWith(_area))
                {
                    Location = p;
                    Show();
                    NativeMethods.DisableTransitions(Handle);
                    return;
                }
            }
            // 영역 밖에 둘 곳이 없으면(전체 화면 등) 안내창을 띄우지 않음
        }

        public void SetText(string text)
        {
            if (!Visible || IsDisposed) return;
            try { BeginInvoke(() => _label.Text = text); } catch { }
        }
    }
}
