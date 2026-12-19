using System.Runtime.InteropServices;
using static WinCapture.NativeMethods;

namespace WinCapture;

/// <summary>
/// 전역 단축키(RegisterHotKey)와 PrintScreen 키 가로채기를 담당합니다.
/// - 등록에 실패한 단축키(부팅 직후 다른 프로그램과 겹침 등)는 30초마다 다시 시도합니다.
/// - PrintScreen 훅은 전용 스레드에서 돌려, 화면이 바쁠 때도 Windows가 훅을 끊지 않게 합니다.
/// </summary>
internal sealed class HotkeyManager : NativeWindow, IDisposable
{
    public event Action<CaptureMode> HotkeyPressed;

    private readonly Dictionary<int, CaptureMode> _registered = new();
    private readonly List<HotkeyItem> _pending = new();
    private readonly System.Windows.Forms.Timer _retryTimer;
    private readonly SynchronizationContext _ui;
    private PrintScreenHook _hook;
    private int _nextId = 1;

    public HotkeyManager()
    {
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        CreateHandle(new CreateParams { Parent = new IntPtr(-3) }); // 메시지 전용 창
        _retryTimer = new System.Windows.Forms.Timer { Interval = 30_000 };
        _retryTimer.Tick += (_, _) => RetryPending();
    }

    /// <summary>설정대로 단축키를 다시 등록하고, 등록에 실패한 단축키 목록을 돌려줍니다.</summary>
    public List<string> Apply(AppSettings s)
    {
        foreach (var id in _registered.Keys) UnregisterHotKey(Handle, id);
        _registered.Clear();
        _pending.Clear();

        foreach (var h in s.Hotkeys.Where(h => h.Enabled && h.Mode != CaptureMode.Unit))
            if (!TryRegister(h)) _pending.Add(h.Clone());

        if (_pending.Count > 0) _retryTimer.Start(); else _retryTimer.Stop();
        var failed = _pending.Select(h => $"{CaptureModeNames.Get(h.Mode)} ({h})").ToList();
        if (failed.Count > 0) Log.Error("단축키 등록 실패: " + string.Join(", ", failed));
        else Log.Info("단축키 등록: " + string.Join(", ", s.Hotkeys.Where(h => h.Enabled).Select(h => h.ToString())));

        if (s.PrintScreenEnabled)
        {
            _hook ??= new PrintScreenHook(mode => _ui.Post(_ => HotkeyPressed?.Invoke(mode), null));
            _hook.Mode = s.PrintScreenMode;
        }
        else
        {
            _hook?.Dispose();
            _hook = null;
        }
        return failed;
    }

    private bool TryRegister(HotkeyItem h)
    {
        uint mods = MOD_NOREPEAT;
        if (h.Win) mods |= MOD_WIN;
        if (h.Ctrl) mods |= MOD_CONTROL;
        if (h.Shift) mods |= MOD_SHIFT;
        if (h.Alt) mods |= MOD_ALT;
        int id = _nextId++;
        if (!RegisterHotKey(Handle, id, mods, (uint)h.Key)) return false;
        _registered[id] = h.Mode;
        return true;
    }

    private void RetryPending()
    {
        for (int i = _pending.Count - 1; i >= 0; i--)
        {
            if (TryRegister(_pending[i]))
            {
                Log.Info($"단축키 다시 등록 성공: {_pending[i]}");
                _pending.RemoveAt(i);
            }
        }
        if (_pending.Count == 0) _retryTimer.Stop();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_HOTKEY && _registered.TryGetValue((int)m.WParam, out var mode))
        {
            HotkeyPressed?.Invoke(mode);
            return;
        }
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        _retryTimer.Stop();
        _retryTimer.Dispose();
        foreach (var id in _registered.Keys) UnregisterHotKey(Handle, id);
        _registered.Clear();
        _hook?.Dispose();
        _hook = null;
        DestroyHandle();
    }

    /// <summary>PrintScreen 키를 가로채는 저수준 키보드 훅 (전용 스레드).</summary>
    private sealed class PrintScreenHook : IDisposable
    {
        public volatile CaptureMode ModeValue;
        public CaptureMode Mode { get => ModeValue; set => ModeValue = value; }

        private readonly Action<CaptureMode> _onPress;
        private readonly Thread _thread;
        private LowLevelKeyboardProc _proc; // GC 방지
        private IntPtr _hook;
        private uint _threadId;
        private bool _swallowUp;
        private readonly ManualResetEventSlim _started = new();

        public PrintScreenHook(Action<CaptureMode> onPress)
        {
            _onPress = onPress;
            _thread = new Thread(Run) { IsBackground = true, Name = "PrintScreenHook" };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
            _started.Wait(3000);
        }

        private void Install()
        {
            if (_hook != IntPtr.Zero) UnhookWindowsHookEx(_hook);
            _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(null), 0);
            if (_hook == IntPtr.Zero) Log.Error($"PrintScreen 훅 설치 실패 (오류 {Marshal.GetLastWin32Error()})");
        }

        private void Run()
        {
            _threadId = GetCurrentThreadId();
            _proc = Callback;
            Install();
            Log.Info("PrintScreen 훅 설치");
            // Windows가 훅을 조용히 끊는 경우에 대비해 2분마다 다시 설치
            SetTimer(IntPtr.Zero, UIntPtr.Zero, 120_000, IntPtr.Zero);
            _started.Set();
            while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                if (msg.message == WM_TIMER) Install();
            }
            if (_hook != IntPtr.Zero) UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }

        private IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                if (info.vkCode == VK_SNAPSHOT)
                {
                    int msg = (int)wParam;
                    bool down = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN;
                    bool up = msg == WM_KEYUP || msg == WM_SYSKEYUP;
                    bool modifier = IsKeyDown(VK_CONTROL) || IsKeyDown(VK_MENU) || IsKeyDown(VK_SHIFT) ||
                                    IsKeyDown(VK_LWIN) || IsKeyDown(VK_RWIN);
                    if (down && !modifier)
                    {
                        if (!_swallowUp) _onPress(ModeValue); // 길게 누를 때 반복 실행 방지
                        _swallowUp = true;
                        return (IntPtr)1;
                    }
                    if (up && _swallowUp)
                    {
                        _swallowUp = false;
                        return (IntPtr)1;
                    }
                }
            }
            return CallNextHookEx(_hook, nCode, wParam, lParam);
        }

        public void Dispose()
        {
            if (_threadId != 0) PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        }
    }
}
