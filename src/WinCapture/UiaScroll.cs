using System.Windows.Automation;

namespace WinCapture;

/// <summary>
/// 창 안의 스크롤 영역 찾기 (UI 자동화). 크롬·엣지 웹페이지처럼 창은 하나인데
/// 안에 스크롤 영역이 여러 개인 경우, 마우스 아래에서 실제로 스크롤되는 부분만 골라 줍니다.
/// UI 스레드를 막지 않도록 백그라운드(MTA) 스레드에서 부릅니다.
/// </summary>
internal static class UiaScroll
{
    public static Rectangle Find(Point p)
    {
        try
        {
            var el = AutomationElement.FromPoint(new System.Windows.Point(p.X, p.Y));
            var walker = TreeWalker.ControlViewWalker;
            for (int depth = 0; el != null && depth < 40; depth++)
            {
                if (el.TryGetCurrentPattern(ScrollPattern.Pattern, out object pat) &&
                    pat is ScrollPattern sp && sp.Current.VerticallyScrollable)
                {
                    var b = el.Current.BoundingRectangle;
                    if (!b.IsEmpty && b.Width >= 40 && b.Height >= 40)
                    {
                        var r = Rectangle.FromLTRB((int)Math.Round(b.Left), (int)Math.Round(b.Top),
                                                   (int)Math.Round(b.Right), (int)Math.Round(b.Bottom));
                        if (r.Contains(p)) return r;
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
        return Rectangle.Empty;
    }
}
