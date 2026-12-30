using System.Windows.Automation;

namespace WinCapture;

/// <summary>
/// 창 안의 스크롤 영역 찾기 (UI 자동화). 크롬·엣지 웹페이지처럼 창은 하나인데
/// 안에 스크롤 영역이 여러 개인 경우, 마우스 아래에서 실제로 스크롤되는 부분만 골라 줍니다.
/// UI 스레드를 막지 않도록 백그라운드(MTA) 스레드에서 부릅니다.
/// </summary>
internal static class UiaScroll
{
    public static Rectangle Find(Point p, bool log = false)
    {
        var chain = log ? new System.Text.StringBuilder() : null;
        try
        {
            var el = AutomationElement.FromPoint(new System.Windows.Point(p.X, p.Y));
            var walker = TreeWalker.ControlViewWalker;
            // 크롬·엣지는 좌표로 찾으면 웹페이지(Document)까지만 나올 때가 있어서, 그 안의 스크롤 칸을 직접 찾아봄
            if (el != null && el.Current.ControlType == ControlType.Document)
            {
                var inner = FindInside(el, p);
                if (!inner.IsEmpty)
                {
                    if (chain != null) Log.Info($"스크롤 영역 찾음(웹페이지 안) {inner}");
                    return inner;
                }
            }
            for (int depth = 0; el != null && depth < 40; depth++)
            {
                if (chain != null)
                {
                    var c = el.Current;
                    chain.Append($" > {c.ControlType.ProgrammaticName.Replace("ControlType.", "")}[{c.ClassName}] {c.BoundingRectangle}");
                    if (el.TryGetCurrentPattern(ScrollPattern.Pattern, out object sp0)) chain.Append($" scroll(v={((ScrollPattern)sp0).Current.VerticallyScrollable})");
                }
                if (el.TryGetCurrentPattern(ScrollPattern.Pattern, out object pat) &&
                    pat is ScrollPattern sp && sp.Current.VerticallyScrollable)
                {
                    var b = el.Current.BoundingRectangle;
                    if (!b.IsEmpty && b.Width >= 40 && b.Height >= 40)
                    {
                        var r = Rectangle.FromLTRB((int)Math.Round(b.Left), (int)Math.Round(b.Top),
                                                   (int)Math.Round(b.Right), (int)Math.Round(b.Bottom));
                        if (r.Contains(p))
                        {
                            if (chain != null) Log.Info($"스크롤 영역 찾음 {r}:{chain}");
                            return r;
                        }
                    }
                }
                if (el.Current.ControlType == ControlType.Window) break;
                el = walker.GetParent(el);
            }
        }
        catch (Exception ex)
        {
            Log.Info($"UI 자동화로 스크롤 영역 찾기 실패: {ex.GetType().Name}");
        }
        if (chain != null) Log.Info($"스크롤 영역 못 찾음 {p}:{chain}");
        return Rectangle.Empty;
    }

    private static Rectangle FindInside(AutomationElement doc, Point p)
    {
        var best = Rectangle.Empty;
        var all = doc.FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.IsScrollPatternAvailableProperty, true));
        foreach (AutomationElement e in all)
        {
            if (!e.TryGetCurrentPattern(ScrollPattern.Pattern, out object pat) ||
                pat is not ScrollPattern sp || !sp.Current.VerticallyScrollable) continue;
            var b = e.Current.BoundingRectangle;
            if (b.IsEmpty || b.Width < 40 || b.Height < 40) continue;
            var r = Rectangle.FromLTRB((int)Math.Round(b.Left), (int)Math.Round(b.Top),
                                       (int)Math.Round(b.Right), (int)Math.Round(b.Bottom));
            if (!r.Contains(p)) continue;
            if (best.IsEmpty || (long)r.Width * r.Height < (long)best.Width * best.Height) best = r;
        }
        return best;
    }
}
