using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace WinCapture;

public enum CaptureMode { Region, Window, Unit, FullScreen, Scroll, FixedSize }

public static class CaptureModes
{
    /// <summary>실제로 쓰는 캡처 방식 (단위영역 제외).</summary>
    public static readonly CaptureMode[] Used =
        { CaptureMode.Region, CaptureMode.Window, CaptureMode.FullScreen, CaptureMode.Scroll, CaptureMode.FixedSize };
}

public static class CaptureModeNames
{
    public static string Get(CaptureMode m) => m switch
    {
        CaptureMode.Region => "직접지정",
        CaptureMode.Window => "창 캡처",
        CaptureMode.Unit => "단위영역",
        CaptureMode.FullScreen => "전체캡처",
        CaptureMode.Scroll => "스크롤캡처",
        CaptureMode.FixedSize => "크기지정",
        _ => m.ToString()
    };

    public static string GetLong(CaptureMode m) => m switch
    {
        CaptureMode.Region => "직접 지정 캡처",
        CaptureMode.Window => "창 캡처",
        CaptureMode.Unit => "단위영역 캡처",
        CaptureMode.FullScreen => "전체화면 캡처",
        CaptureMode.Scroll => "스크롤 캡처",
        CaptureMode.FixedSize => "크기 지정 캡처",
        _ => m.ToString()
    };
}

public class HotkeyItem
{
    public CaptureMode Mode { get; set; }
    public bool Enabled { get; set; }
    public bool Win { get; set; }
    public bool Ctrl { get; set; } = true;
    public bool Shift { get; set; } = true;
    public bool Alt { get; set; }
    public Keys Key { get; set; }

    public HotkeyItem Clone() => (HotkeyItem)MemberwiseClone();

    public override string ToString()
    {
        var parts = new List<string>();
        if (Win) parts.Add("Win");
        if (Ctrl) parts.Add("Ctrl");
        if (Shift) parts.Add("Shift");
        if (Alt) parts.Add("Alt");
        parts.Add(KeyName(Key));
        return string.Join("+", parts);
    }

    public static string KeyName(Keys k)
    {
        var s = k.ToString();
        return s.Length == 2 && s[0] == 'D' && char.IsDigit(s[1]) ? s.Substring(1) : s;
    }
}

public class AppSettings
{
    // 일반 설정
    public bool OverlayOnLaunch { get; set; } = true;
    public bool RunAtStartup { get; set; } = true;
    public bool CloseToTray { get; set; } = true;
    public bool CopyToClipboard { get; set; } = true;
    public string GuideColor { get; set; } = "빨강";

    // 고급 설정
    public string ImageFormat { get; set; } = "PNG";
    public int JpegQuality { get; set; } = 100;
    public string FilePrefix { get; set; } = "";
    public string FileDateFormat { get; set; } = "yyyyMMdd_HHmmss";
    public bool AutoSave { get; set; } = true;
    public string SaveFolder { get; set; } = DefaultSaveFolder;

    // 크기지정 캡처: 마지막 박스 위치/크기 (화면 좌표, 처음엔 미설정)
    public int FixedX { get; set; } = int.MinValue;
    public int FixedY { get; set; } = int.MinValue;
    public int FixedW { get; set; } = 800;
    public int FixedH { get; set; } = 600;

    // 단축키 설정
    public bool PrintScreenEnabled { get; set; } = true;
    public CaptureMode PrintScreenMode { get; set; } = CaptureMode.Region;
    public List<HotkeyItem> Hotkeys { get; set; } = DefaultHotkeys();

    // 실행창
    public bool ShowLauncher { get; set; } = true;   // 캡처할 때 실행창 보기
    public int LauncherLeft { get; set; } = int.MinValue;
    public int LauncherTop { get; set; } = int.MinValue;

    // 1.0.4: 스크롤 캡처 단축키(Ctrl+Shift+S)를 한 번 켜 줌
    public bool ScrollHotkeyMigrated { get; set; }

    public static string DefaultSaveFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "캡쳐");

    public static List<HotkeyItem> DefaultHotkeys() => new()
    {
        new HotkeyItem { Mode = CaptureMode.Region, Enabled = true, Key = Keys.C },
        new HotkeyItem { Mode = CaptureMode.Window, Key = Keys.W },
        new HotkeyItem { Mode = CaptureMode.FullScreen, Key = Keys.A },
        new HotkeyItem { Mode = CaptureMode.Scroll, Enabled = true, Key = Keys.S },
        new HotkeyItem { Mode = CaptureMode.FixedSize, Key = Keys.F },
    };

    public static readonly (string Name, Color Color)[] GuideColors =
    {
        ("빨강", Color.FromArgb(255, 0, 0)),
        ("파랑", Color.FromArgb(0, 120, 255)),
        ("초록", Color.FromArgb(0, 200, 70)),
        ("노랑", Color.FromArgb(255, 210, 0)),
        ("보라", Color.FromArgb(170, 60, 255)),
        ("검정", Color.Black),
        ("흰색", Color.White),
    };

    [JsonIgnore]
    public Color GuideColorValue
    {
        get
        {
            foreach (var (n, c) in GuideColors) if (n == GuideColor) return c;
            return Color.Red;
        }
    }

    public AppSettings Clone()
    {
        var json = JsonSerializer.Serialize(this, SettingsStore.JsonOptions);
        return JsonSerializer.Deserialize<AppSettings>(json, SettingsStore.JsonOptions);
    }

    /// <summary>누락된 단축키 항목 등을 채워 넣습니다 (이전 버전 설정 파일 호환).</summary>
    public void Normalize()
    {
        Hotkeys ??= DefaultHotkeys();
        Hotkeys.RemoveAll(h => h.Mode == CaptureMode.Unit); // 단위영역은 사용 안 함
        if (PrintScreenMode == CaptureMode.Unit) PrintScreenMode = CaptureMode.Region;
        foreach (var def in DefaultHotkeys())
            if (!Hotkeys.Any(h => h.Mode == def.Mode)) Hotkeys.Add(def);
        if (!ScrollHotkeyMigrated)
        {
            ScrollHotkeyMigrated = true;
            var sc = Hotkeys.First(h => h.Mode == CaptureMode.Scroll);
            var want = new HotkeyItem { Mode = CaptureMode.Scroll, Enabled = true, Key = Keys.S };
            if (!sc.Enabled && !Hotkeys.Any(h => h.Enabled && h.Mode != CaptureMode.Scroll && h.ToString() == want.ToString()))
            {
                sc.Enabled = true; sc.Ctrl = true; sc.Shift = true; sc.Alt = false; sc.Win = false; sc.Key = Keys.S;
            }
        }
        Hotkeys = Hotkeys.GroupBy(h => h.Mode).Select(g => g.First()).OrderBy(h => h.Mode).ToList();
        FixedW = Math.Clamp(FixedW, 10, 20000);
        FixedH = Math.Clamp(FixedH, 10, 20000);
        if (string.IsNullOrWhiteSpace(SaveFolder)) SaveFolder = DefaultSaveFolder;
        if (string.IsNullOrWhiteSpace(FileDateFormat)) FileDateFormat = "yyyyMMdd_HHmmss";
        if (ImageFormat is not ("PNG" or "JPG" or "BMP")) ImageFormat = "PNG";
        JpegQuality = Math.Clamp(JpegQuality, 1, 100);
    }
}

public static class SettingsStore
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string DataFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WinCapture");

    private static string FilePath => Path.Combine(DataFolder, "settings.json");

    public static AppSettings Load()
    {
        AppSettings s = null;
        try
        {
            if (File.Exists(FilePath))
                s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), JsonOptions);
        }
        catch { }
        s ??= new AppSettings();
        s.Normalize();
        return s;
    }

    public static void Save(AppSettings s)
    {
        try
        {
            Directory.CreateDirectory(DataFolder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(s, JsonOptions));
        }
        catch { }
    }

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "WinCapture";

    public static void ApplyStartup(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (enabled)
                key.SetValue(RunValue, $"\"{Environment.ProcessPath}\" --tray");
            else if (key.GetValue(RunValue) != null)
                key.DeleteValue(RunValue, false);
        }
        catch { }
    }
}
