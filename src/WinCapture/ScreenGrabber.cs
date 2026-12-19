using System.Drawing.Imaging;

namespace WinCapture;

internal static class ScreenGrabber
{
    public static Rectangle VirtualScreen => SystemInformation.VirtualScreen;

    /// <summary>화면의 지정 영역(물리 픽셀 좌표)을 그대로 복사합니다.</summary>
    public static Bitmap Grab(Rectangle area)
    {
        var bmp = new Bitmap(Math.Max(1, area.Width), Math.Max(1, area.Height), PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.CopyFromScreen(area.Location, Point.Empty, area.Size, CopyPixelOperation.SourceCopy);
        }
        return bmp;
    }

    /// <summary>모든 모니터(확장 화면 포함)를 한 장으로.</summary>
    public static Bitmap GrabVirtualScreen() => Grab(VirtualScreen);

    public static Bitmap Crop(Bitmap source, Rectangle rect)
    {
        rect.Intersect(new Rectangle(Point.Empty, source.Size));
        if (rect.Width <= 0 || rect.Height <= 0) return null;
        var bmp = new Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
            g.DrawImage(source, new Rectangle(Point.Empty, rect.Size), rect, GraphicsUnit.Pixel);
        }
        return bmp;
    }
}
