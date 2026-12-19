namespace WinCapture;

internal static class Program
{
    public const string MutexName = "WinCapture_SingleInstance_8C3B2F7A";
    public const string ShowEventName = "WinCapture_ShowLauncher_8C3B2F7A";

    [STAThread]
    private static void Main(string[] args)
    {
        using var mutex = new Mutex(true, MutexName, out bool createdNew);
        if (!createdNew)
        {
            // 이미 실행 중이면 기존 프로그램의 실행창을 띄우고 종료
            try
            {
                using var ev = EventWaitHandle.OpenExisting(ShowEventName);
                ev.Set();
            }
            catch { }
            return;
        }

        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) =>
        {
            Log.Error("처리되지 않은 오류", e.Exception);
            if (!Environment.GetCommandLineArgs().Contains("--test"))
                MessageBox.Show("오류가 발생했습니다.\n\n" + e.Exception.Message, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Error);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => { ScrollCursor.Restore(); Log.Error("치명적 오류", e.ExceptionObject as Exception); };
        Application.ApplicationExit += (_, _) => ScrollCursor.Restore();
        ScrollCursor.RestoreAlways(); // 지난번에 비정상 종료돼 커서가 바뀐 채라면 원래대로
        Log.Info($"시작 {AppInfo.Version} args=[{string.Join(" ", args)}]");

        Application.Run(new AppController(args));
    }
}

internal static class AppInfo
{
    public const string Name = "윈캡쳐";
    public const string GitHubOwner = "persewoss-cell";
    public const string GitHubRepo = "screenshot-tool";

    public static Version Version
    {
        get
        {
            var v = typeof(AppInfo).Assembly.GetName().Version ?? new Version(1, 0, 0);
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }
    }

    private static Icon _icon;
    public static Icon Icon
    {
        get
        {
            if (_icon == null)
            {
                using var s = typeof(AppInfo).Assembly.GetManifestResourceStream("WinCapture.ico");
                _icon = s != null ? new Icon(s) : SystemIcons.Application;
            }
            return _icon;
        }
    }

    public static Icon SmallIcon => new Icon(Icon, SystemInformation.SmallIconSize);
}
