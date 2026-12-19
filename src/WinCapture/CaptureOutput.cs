using System.Drawing.Imaging;

namespace WinCapture;

/// <summary>캡처 결과 처리: 클립보드 복사, 자동 저장.</summary>
internal static class CaptureOutput
{
    /// <summary>처리 중 문제가 있으면 안내 문구를, 없으면 null을 돌려줍니다.</summary>
    public static string Deliver(Bitmap bmp, AppSettings s)
    {
        string error = null;
        if (s.CopyToClipboard && !CopyToClipboard(bmp))
            error = "클립보드에 복사하지 못했습니다.";
        if (s.AutoSave)
        {
            try
            {
                var path = SaveToFolder(bmp, s, s.SaveFolder);
                Log.Info($"저장: {path} ({bmp.Width}x{bmp.Height})");
            }
            catch (Exception ex)
            {
                Log.Error("자동 저장 실패", ex);
                error = "자동 저장에 실패했습니다.\n" + ex.Message;
            }
        }
        return error;
    }

    public static bool CopyToClipboard(Image img)
    {
        using var rgb = new Bitmap(img.Width, img.Height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(rgb)) g.DrawImageUnscaled(img, 0, 0);
        for (int i = 0; i < 5; i++)
        {
            try
            {
                Clipboard.SetDataObject(new DataObject(DataFormats.Bitmap, rgb), true, 3, 100);
                return true;
            }
            catch (Exception ex)
            {
                if (i == 4) Log.Error("클립보드 복사 실패", ex);
                Thread.Sleep(80);
            }
        }
        return false;
    }

    public static string Extension(AppSettings s) => s.ImageFormat switch
    {
        "JPG" => ".jpg",
        "BMP" => ".bmp",
        _ => ".png",
    };

    public static string MakeFileName(AppSettings s, DateTime time)
    {
        string date;
        try { date = time.ToString(s.FileDateFormat); } catch { date = time.ToString("yyyyMMdd_HHmmss"); }
        var name = (s.FilePrefix ?? "") + date;
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return name;
    }

    public static string SaveToFolder(Image img, AppSettings s, string folder)
    {
        Directory.CreateDirectory(folder);
        string baseName = MakeFileName(s, DateTime.Now);
        string ext = Extension(s);
        string path = Path.Combine(folder, baseName + ext);
        for (int i = 1; File.Exists(path); i++)
            path = Path.Combine(folder, $"{baseName}_{i}{ext}");
        SaveImage(img, path, s);
        return path;
    }

    public static void SaveImage(Image img, string path, AppSettings s)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is ".jpg" or ".jpeg")
        {
            using var rgb = new Bitmap(img.Width, img.Height, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(rgb)) { g.Clear(Color.White); g.DrawImageUnscaled(img, 0, 0); }
            var codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
            using var p = new EncoderParameters(1);
            p.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)s.JpegQuality);
            rgb.Save(path, codec, p);
        }
        else if (ext == ".bmp")
        {
            using var rgb = new Bitmap(img.Width, img.Height, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(rgb)) g.DrawImageUnscaled(img, 0, 0);
            rgb.Save(path, ImageFormat.Bmp);
        }
        else
        {
            img.Save(path, ImageFormat.Png);
        }
    }

    /// <summary>이전 버전의 캡처목록 보관 폴더를 지웁니다.</summary>
    public static void CleanupOldHistory()
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinCapture", "history");
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
        catch { }
    }
}

/// <summary>문제 확인용 기록 (%LocalAppData%\WinCapture\log.txt, 최대 약 200KB).</summary>
internal static class Log
{
    private static readonly object Gate = new();

    public static string FilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinCapture", "log.txt");

    public static void Info(string msg) => Write("INFO", msg);

    public static void Error(string msg, Exception ex = null) =>
        Write("ERROR", ex == null ? msg : $"{msg}: {ex}");

    private static void Write(string level, string msg)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                var fi = new FileInfo(FilePath);
                if (fi.Exists && fi.Length > 200_000) fi.Delete();
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {msg}{Environment.NewLine}");
            }
        }
        catch { }
    }
}
