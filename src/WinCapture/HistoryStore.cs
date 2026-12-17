using System.Drawing.Imaging;

namespace WinCapture;

/// <summary>최근 캡처 목록. 캡처 이미지를 %LocalAppData%\WinCapture\history 에 보관합니다.</summary>
internal static class HistoryStore
{
    public const int MaxItems = 10;
    public static event Action Changed;

    public static string Folder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinCapture", "history");

    public static List<string> List()
    {
        try
        {
            if (!Directory.Exists(Folder)) return new List<string>();
            return Directory.GetFiles(Folder, "*.png").OrderByDescending(f => Path.GetFileName(f)).ToList();
        }
        catch { return new List<string>(); }
    }

    /// <summary>목록에 추가합니다. 최근 MaxItems개만 남기고 오래된 이미지는 자동으로 지웁니다.</summary>
    public static void Add(Bitmap bmp)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            string name = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff") + ".png";
            bmp.Save(Path.Combine(Folder, name), ImageFormat.Png);
            foreach (var old in List().Skip(MaxItems))
            {
                try { File.Delete(old); } catch { }
            }
            Changed?.Invoke();
        }
        catch { }
    }

    public static void Delete(IEnumerable<string> files)
    {
        foreach (var f in files) { try { File.Delete(f); } catch { } }
        Changed?.Invoke();
    }

    public static void Clear() => Delete(List());

    public static string DisplayName(string file)
    {
        var n = Path.GetFileNameWithoutExtension(file);
        if (DateTime.TryParseExact(n, "yyyyMMdd_HHmmss_fff", null, System.Globalization.DateTimeStyles.None, out var dt))
            return dt.ToString("MM-dd HH:mm:ss");
        return n;
    }
}

/// <summary>캡처 결과 처리: 클립보드 복사, 자동 저장, 캡처목록 추가.</summary>
internal static class CaptureOutput
{
    public static string Deliver(Bitmap bmp, AppSettings s)
    {
        string error = null;
        if (s.CopyToClipboard)
        {
            if (!CopyToClipboard(bmp)) error = "클립보드에 복사하지 못했습니다.";
        }
        if (s.AutoSave)
        {
            try { SaveToFolder(bmp, s, s.SaveFolder); }
            catch (Exception ex) { error = "자동 저장에 실패했습니다.\n" + ex.Message; }
        }
        HistoryStore.Add(bmp);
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
                Clipboard.SetImage(rgb);
                return true;
            }
            catch { Thread.Sleep(80); }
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
}
