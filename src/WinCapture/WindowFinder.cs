using static WinCapture.NativeMethods;

namespace WinCapture;

/// <summary>캡처 직전 화면에 보이는 창과 그 안의 컨트롤(단위영역) 위치를 찾아둡니다.</summary>
internal sealed class WindowFinder
{
    private sealed class WinInfo
    {
        public IntPtr Handle;
        public Rectangle Bounds;
        public List<Rectangle> Children; // 필요할 때 채움
    }

    private readonly List<WinInfo> _windows = new();

    public WindowFinder()
    {
        uint myPid = (uint)Environment.ProcessId;
        EnumWindows((h, _) =>
        {
            try
            {
                if (!IsWindowVisible(h) || IsIconic(h)) return true;
                GetWindowThreadProcessId(h, out uint pid);
                if (pid == myPid) return true;
                long ex = (long)GetWindowLongPtr(h, GWL_EXSTYLE);
                if ((ex & WS_EX_TRANSPARENT) != 0) return true;
                if (DwmGetWindowAttribute(h, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return true;
                Rectangle r;
                if (DwmGetWindowAttribute(h, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT rc, System.Runtime.InteropServices.Marshal.SizeOf<RECT>()) == 0)
                    r = rc.ToRectangle();
                else if (GetWindowRect(h, out rc)) r = rc.ToRectangle();
                else return true;
                if (r.Width <= 1 || r.Height <= 1) return true;
                _windows.Add(new WinInfo { Handle = h, Bounds = r });
            }
            catch { }
            return true;
        }, IntPtr.Zero);
    }

    /// <summary>화면 좌표 p 아래의 창(또는 단위영역) 사각형을 화면 좌표로 돌려줍니다.</summary>
    public Rectangle Hit(Point p, bool unit)
    {
        foreach (var w in _windows)
        {
            if (!w.Bounds.Contains(p)) continue;
            if (!unit) return w.Bounds;

            w.Children ??= CollectChildren(w);
            Rectangle best = w.Bounds;
            long bestArea = (long)best.Width * best.Height;
            foreach (var c in w.Children)
            {
                if (!c.Contains(p)) continue;
                long a = (long)c.Width * c.Height;
                if (a < bestArea) { best = c; bestArea = a; }
            }
            return best;
        }
        return Rectangle.Empty;
    }

    private static List<Rectangle> CollectChildren(WinInfo w)
    {
        var list = new List<Rectangle>();
        EnumChildWindows(w.Handle, (h, _) =>
        {
            if (IsWindowVisible(h) && GetWindowRect(h, out RECT rc))
            {
                var r = Rectangle.Intersect(rc.ToRectangle(), w.Bounds);
                if (r.Width > 4 && r.Height > 4) list.Add(r);
            }
            return list.Count < 5000;
        }, IntPtr.Zero);
        return list;
    }
}
