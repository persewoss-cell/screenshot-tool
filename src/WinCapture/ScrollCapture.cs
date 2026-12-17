using System.Drawing.Imaging;
using static WinCapture.NativeMethods;

namespace WinCapture;

/// <summary>
/// 스크롤 캡처: 선택한 영역 위에서 마우스 휠을 자동으로 굴리며 화면을 여러 장 찍고,
/// 겹치는 부분을 찾아 한 장의 긴 이미지로 이어 붙입니다.
/// </summary>
internal static class ScrollCapture
{
    private const int MaxSteps = 120;
    private const int MaxHeight = 30000;
    private const int IgnoreRightPx = 24; // 스크롤바 영역은 비교에서 제외

    public static async Task<Bitmap> RunAsync(Rectangle area)
    {
        using var status = new ScrollStatusForm(area);
        status.ShowStatus();

        GetCursorPos(out var oldCursor);
        try
        {
            return await Task.Run(() => CaptureLoop(area, status));
        }
        finally
        {
            SetCursorPos(oldCursor.X, oldCursor.Y);
            status.Close();
        }
    }

    private static Bitmap CaptureLoop(Rectangle area, ScrollStatusForm status)
    {
        var center = new Point(area.X + area.Width / 2, area.Y + area.Height / 2);
        SetCursorPos(center.X, center.Y);
        Thread.Sleep(120);

        int notches = Math.Clamp(area.Height / 220, 1, 5);
        var first = ScreenGrabber.Grab(area);
        var prevHashes = RowHashes(first, out var prevUniform);
        var segments = new List<(Bitmap bmp, int fromY)> { (first, 0) };
        int total = first.Height;
        int noMove = 0;

        for (int step = 0; step < MaxSteps && total < MaxHeight; step++)
        {
            if (IsKeyDown(VK_ESCAPE) || IsKeyDown(VK_RBUTTON)) break;

            SetCursorPos(center.X, center.Y);
            SendWheel(-120 * notches);
            Thread.Sleep(380);
            if (IsKeyDown(VK_ESCAPE) || IsKeyDown(VK_RBUTTON)) break;

            var cur = ScreenGrabber.Grab(area);
            var curHashes = RowHashes(cur, out var curUniform);
            int dy = FindShift(prevHashes, prevUniform, curHashes, curUniform);

            if (dy <= 0)
            {
                cur.Dispose();
                // 부드러운 스크롤이 아직 끝나지 않았을 수 있으니 한 번 더 기다려 봄
                if (++noMove >= 2) break;
                Thread.Sleep(300);
                continue;
            }
            noMove = 0;
            segments.Add((cur, cur.Height - dy));
            total += dy;
            prevHashes = curHashes;
            prevUniform = curUniform;
            status.SetText($"스크롤 캡처 중... {total}px  (Esc: 멈추기)");
        }

        total = Math.Min(total, MaxHeight);
        var result = new Bitmap(area.Width, total, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(result))
        {
            int y = 0;
            foreach (var (bmp, fromY) in segments)
            {
                int h = Math.Min(bmp.Height - fromY, total - y);
                if (h <= 0) break;
                g.DrawImage(bmp, new Rectangle(0, y, bmp.Width, h), new Rectangle(0, fromY, bmp.Width, h), GraphicsUnit.Pixel);
                y += h;
            }
        }
        foreach (var (bmp, _) in segments) bmp.Dispose();
        return result;
    }

    /// <summary>각 행의 해시값. 한 색으로만 된 행(빈 줄)은 따로 표시합니다.</summary>
    private static unsafe ulong[] RowHashes(Bitmap bmp, out bool[] uniform)
    {
        int w = Math.Max(1, bmp.Width - (bmp.Width > IgnoreRightPx * 3 ? IgnoreRightPx : 0));
        int h = bmp.Height;
        var hashes = new ulong[h];
        uniform = new bool[h];
        var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (int y = 0; y < h; y++)
            {
                uint* row = (uint*)((byte*)data.Scan0 + (long)y * data.Stride);
                ulong hash = 1469598103934665603UL;
                uint firstPx = row[0] & 0xFFFFFF;
                bool same = true;
                for (int x = 0; x < w; x++)
                {
                    uint px = row[x] & 0xFFFFFF;
                    if (px != firstPx) same = false;
                    hash = (hash ^ px) * 1099511628211UL;
                }
                hashes[y] = hash;
                uniform[y] = same;
            }
        }
        finally
        {
            bmp.UnlockBits(data);
        }
        return hashes;
    }

    /// <summary>
    /// 이전 화면 대비 내용이 위로 몇 픽셀 올라갔는지 찾습니다.
    /// 0 이하면 움직이지 않은 것(끝까지 스크롤됨)으로 봅니다.
    /// </summary>
    private static int FindShift(ulong[] prev, bool[] prevUniform, ulong[] cur, bool[] curUniform)
    {
        int h = Math.Min(prev.Length, cur.Length);

        // 완전히 같은 화면이면 더 이상 스크롤되지 않은 것
        int same = 0;
        for (int y = 0; y < h; y++) if (prev[y] == cur[y]) same++;
        if (same >= h - 2) return 0;

        int bestDy = -1;
        double bestScore = 0;
        int bestMatches = 0;
        for (int dy = 1; dy < h - 8; dy++)
        {
            int overlap = h - dy;
            int compared = 0, matches = 0;
            for (int y = 0; y < overlap; y++)
            {
                if (curUniform[y] && prevUniform[y + dy]) continue;
                compared++;
                if (prev[y + dy] == cur[y]) matches++;
            }
            if (compared < 6) continue;
            double score = (double)matches / compared;
            if (score > bestScore + 0.0001 || (Math.Abs(score - bestScore) < 0.0001 && matches > bestMatches))
            {
                bestScore = score;
                bestDy = dy;
                bestMatches = matches;
            }
        }
        return bestScore >= 0.5 && bestMatches >= 5 ? bestDy : 0;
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

        public void ShowStatus()
        {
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
