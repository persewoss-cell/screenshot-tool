using System.Runtime.InteropServices;
using static WinCapture.NativeMethods;

namespace WinCapture;

/// <summary>전역 단축키(RegisterHotKey)와 PrintScreen 키 가로채기(저수준 키보드 훅)를 담당합니다.</summary>
internal sealed class HotkeyManager : NativeWindow, IDisposable
{
    public event Action<CaptureMode> HotkeyPressed;

    private readonly Dictionary<int, CaptureMode> _ids = new();
    private IntPtr _hook = IntPtr.Zero;
    private LowLevelKeyboardProc _hookProc; // GC 방지용 참조
    private bool _printScreenEnabled;
    private CaptureMode _printScreenMode;
    private bool _swallowPrintScreenUp;

    public HotkeyManager()
    {
        // 메시지 전용 창
        CreateHandle(new CreateParams { Parent = new IntPtr(-3) });
    }

    /// <summary>설정대로 단축키를 다시 등록하고, 등록에 실패한 단축키 목록을 돌려줍니다.</summary>
    public List<string> Apply(AppSettings s)
    {
        foreach (var id in _ids.Keys) UnregisterHotKey(Handle, id);
        _ids.Clear();

        var failed = new List<string>();
        int nextId = 1;
        foreach (var h in s.Hotkeys.Where(h => h.Enabled))
        {
            uint mods = MOD_NOREPEAT;
            if (h.Win) mods |= MOD_WIN;
            if (h.Ctrl) mods |= MOD_CONTROL;
            if (h.Shift) mods |= MOD_SHIFT;
            if (h.Alt) mods |= MOD_ALT;
            int id = nextId++;
            if (RegisterHotKey(Handle, id, mods, (uint)h.Key))
                _ids[id] = h.Mode;
            else
                failed.Add($"{CaptureModeNames.Get(h.Mode)} ({h})");
        }

        _printScreenEnabled = s.PrintScreenEnabled;
        _printScreenMode = s.PrintScreenMode;
        if (_printScreenEnabled && _hook == IntPtr.Zero)
        {
            _hookProc = HookCallback;
            _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _hookProc, GetModuleHandle(null), 0);
        }
        else if (!_printScreenEnabled && _hook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
        return failed;
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && _printScreenEnabled)
        {
            var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
            if (info.vkCode == VK_SNAPSHOT)
            {
                int msg = (int)wParam;
                bool down = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN;
                bool up = msg == WM_KEYUP || msg == WM_SYSKEYUP;
                bool anyModifier = IsKeyDown(VK_CONTROL) || IsKeyDown(VK_MENU) || IsKeyDown(VK_SHIFT) ||
                                   IsKeyDown(VK_LWIN) || IsKeyDown(VK_RWIN);
                if (down && !anyModifier)
                {
                    _swallowPrintScreenUp = true;
                    var mode = _printScreenMode;
                    // 훅 콜백은 빨리 끝나야 하므로 메시지로 넘겨 처리
                    SynchronizationContext.Current?.Post(_ => HotkeyPressed?.Invoke(mode), null);
                    if (SynchronizationContext.Current == null) HotkeyPressed?.Invoke(mode);
                    return (IntPtr)1;
                }
                if (up && _swallowPrintScreenUp)
                {
                    _swallowPrintScreenUp = false;
                    return (IntPtr)1;
                }
            }
        }
        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_HOTKEY && _ids.TryGetValue((int)m.WParam, out var mode))
        {
            HotkeyPressed?.Invoke(mode);
            return;
        }
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        foreach (var id in _ids.Keys) UnregisterHotKey(Handle, id);
        _ids.Clear();
        if (_hook != IntPtr.Zero) UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
        DestroyHandle();
    }
}
