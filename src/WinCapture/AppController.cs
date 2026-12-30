using System.Diagnostics;

namespace WinCapture;

/// <summary>
/// 프로그램 전체 흐름: 트레이 아이콘, 단축키, 실행창, 캡처, 자동 업데이트.
/// 작업표시줄에는 어떤 창도 나타나지 않고, 시계 옆 트레이 아이콘만 표시됩니다.
/// </summary>
internal sealed class AppController : ApplicationContext
{
    private AppSettings _settings;
    private readonly NotifyIcon _tray;
    private readonly LauncherForm _launcher;
    private readonly HotkeyManager _hotkeys;
    private readonly EventWaitHandle _showEvent;
    private readonly RegisteredWaitHandle _showWait;
    private readonly System.Windows.Forms.Timer _updateTimer;
    private readonly bool _testMode;

    private CaptureOverlay _overlay;
    private ScrollPicker _picker;
    private Bitmap _frozen;
    private Rectangle _frozenVirtual;
    private bool _busy;
    private bool _settingsOpen;
    private UpdateForm _updateForm;
    private bool _checkingUpdate;

    public AppController(string[] args)
    {
        _testMode = args.Contains("--test");
        _settings = SettingsStore.Load();
        SettingsStore.ApplyStartup(_settings.RunAtStartup);
        CaptureOutput.CleanupOldHistory();

        _launcher = new LauncherForm();
        _ = _launcher.Handle; // 핸들을 먼저 만들어 UI 스레드 동기화 컨텍스트 준비
        _launcher.ModeClicked += OnLauncherMode;
        _launcher.CancelClicked += CancelAll;
        _launcher.MenuClicked += ShowLauncherMenu;
        _launcher.CloseRequested += OnLauncherClose;
        _launcher.LocationChanged += (_, _) =>
        {
            if (_launcher.Visible)
            {
                _settings.LauncherLeft = _launcher.Left;
                _settings.LauncherTop = _launcher.Top;
            }
        };

        _tray = new NotifyIcon
        {
            Icon = AppInfo.SmallIcon,
            Text = AppInfo.Name,
            Visible = true,
            ContextMenuStrip = BuildTrayMenu(),
        };
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowLauncherOnly(); };

        _hotkeys = new HotkeyManager();
        _hotkeys.HotkeyPressed += m => StartCapture(m, fromHotkey: true);
        var failed = _hotkeys.Apply(_settings);
        if (failed.Count > 0)
            Balloon("단축키 등록 실패", "다른 프로그램에서 사용 중인 단축키가 있습니다(30초마다 다시 시도):\n" + string.Join(", ", failed), ToolTipIcon.Warning);

        // 프로그램을 한 번 더 실행하면 실행창을 띄움
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Program.ShowEventName);
        _showWait = ThreadPool.RegisterWaitForSingleObject(_showEvent,
            (_, _) => { try { _launcher.BeginInvoke(ShowLauncher); } catch { } }, null, -1, false);

        _updateTimer = new System.Windows.Forms.Timer { Interval = 8000 };
        _updateTimer.Tick += async (_, _) =>
        {
            _updateTimer.Interval = 6 * 60 * 60 * 1000; // 이후 6시간마다 확인
            await CheckUpdate(false);
        };
        if (!args.Contains("--no-update")) _updateTimer.Start();

        if (args.Contains("--updated"))
            _launcher.BeginInvoke(() => Balloon(AppInfo.Name, $"버전 {AppInfo.Version}(으)로 업데이트되었습니다."));
        else if (!args.Contains("--tray"))
            _launcher.BeginInvoke(ShowLauncher);
    }

    // ───────────────────────── 메뉴 ─────────────────────────

    private ContextMenuStrip BuildTrayMenu()
    {
        var m = new ContextMenuStrip();
        var open = m.Items.Add("실행창 열기", null, (_, _) => ShowLauncherOnly());
        open.Font = new Font(open.Font, FontStyle.Bold);
        m.Items.Add("저장 폴더 열기", null, (_, _) => OpenSaveFolder());
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("환경설정", null, (_, _) => OpenSettings());
        m.Items.Add("업데이트 확인", null, async (_, _) => await CheckUpdate(true));
        m.Items.Add("도움말", null, (_, _) => ShowHelp());
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("종료", null, (_, _) => ExitApp());
        return m;
    }

    private void ShowLauncherMenu(Control anchor)
    {
        var m = new ContextMenuStrip();
        var view = new ToolStripMenuItem("캡처 실행창 보기") { Checked = _settings.ShowLauncher };
        view.Click += (_, _) =>
        {
            _settings.ShowLauncher = !_settings.ShowLauncher;
            SettingsStore.Save(_settings);
            if (!_settings.ShowLauncher && _launcher.Visible) _launcher.Hide();
        };
        var copy = new ToolStripMenuItem("자동 복사") { Checked = _settings.CopyToClipboard };
        copy.Click += (_, _) => { _settings.CopyToClipboard = !_settings.CopyToClipboard; SettingsStore.Save(_settings); };
        var save = new ToolStripMenuItem("자동 저장") { Checked = _settings.AutoSave };
        save.Click += (_, _) => { _settings.AutoSave = !_settings.AutoSave; SettingsStore.Save(_settings); };
        m.Items.Add(view);
        m.Items.Add(copy);
        m.Items.Add(save);
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("저장 폴더 열기", null, (_, _) => { CancelAll(); OpenSaveFolder(); });
        m.Items.Add("환경설정", null, (_, _) => OpenSettings());
        m.Items.Add("업데이트 확인", null, async (_, _) => { CancelAll(); await CheckUpdate(true); });
        m.Items.Add("도움말", null, (_, _) => ShowHelp());
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("종료", null, (_, _) => ExitApp());
        m.Closed += (_, _) => _launcher.BeginInvoke(m.Dispose);
        m.Show(anchor, new Point(0, anchor.Height));
    }

    // ───────────────────────── 실행창 ─────────────────────────

    /// <summary>프로그램 다시 실행(바로가기 등): 실행창 열기.</summary>
    private async void ShowLauncher()
    {
        if (_busy) return;
        if (_overlay != null)
        {
            _launcher.Show();
            NativeMethods.RaiseTopmost(_launcher.Handle);
            return;
        }
        if (_settings.OverlayOnLaunch)
        {
            if (_launcher.Visible) { _launcher.Hide(); await Task.Delay(60); }
            StartOverlay(CaptureMode.Region, withLauncher: true);
        }
        else
        {
            if (!_launcher.Visible) _launcher.PlaceAt(_settings.LauncherLeft, _settings.LauncherTop);
            _launcher.SetActiveMode(null);
            _launcher.Show();
        }
    }

    /// <summary>트레이 아이콘 왼쪽 클릭 / '실행창 열기': 캡처 화면 없이 실행창만.</summary>
    private void ShowLauncherOnly()
    {
        if (_busy) return;
        if (!_launcher.Visible) _launcher.PlaceAt(_settings.LauncherLeft, _settings.LauncherTop);
        if (_overlay == null && _picker == null) _launcher.SetActiveMode(null);
        _launcher.Show();
        NativeMethods.RaiseTopmost(_launcher.Handle);
    }

    private void HideLauncher()
    {
        if (_launcher.Visible) _launcher.Hide();
        _launcher.SetActiveMode(null);
    }

    private void OnLauncherClose()
    {
        if (_settings.CloseToTray) CancelAll();
        else ExitApp();
    }

    private void CancelAll()
    {
        ClosePicker();
        CloseOverlay();
        HideLauncher();
    }

    // ───────────────────────── 캡처 ─────────────────────────

    /// <summary>실행창 버튼.</summary>
    private void OnLauncherMode(CaptureMode mode)
    {
        if (_busy) return;
        if (_picker != null)
        {
            if (mode == CaptureMode.Scroll) return;
            ClosePicker();
            StartCapture(mode);
            return;
        }
        if (_overlay != null && mode == CaptureMode.Scroll)
        {
            // 스크롤은 정지 화면 없이 실제 화면에서 고름
            CloseOverlay();
            StartScrollPick(withLauncher: true);
            return;
        }
        if (_overlay != null)
        {
            if (mode == CaptureMode.FullScreen)
            {
                OnRegionSelected(new Rectangle(Point.Empty, _frozenVirtual.Size), CaptureMode.FullScreen);
                return;
            }
            // 오버레이가 이미 떠 있으면 같은 정지 화면에서 방식만 바꿈
            _overlay.SetMode(mode);
            _launcher.SetActiveMode(mode);
            return;
        }
        StartCapture(mode);
    }

    /// <summary>단축키 / 메뉴 / 실행창 버튼에서 캡처 시작.</summary>
    private async void StartCapture(CaptureMode mode, bool fromHotkey = false)
    {
        Log.Info($"캡처 요청: {mode}{(fromHotkey ? " (단축키)" : "")}");
        if (_busy || _settingsOpen) return;
        if (_overlay != null || _picker != null)
        {
            OnLauncherMode(mode);
            return;
        }
        if (mode == CaptureMode.Scroll)
        {
            // 스크롤: 화면을 덮지 않고 빨간 테두리 + 스크롤 커서로 대기 → Enter로 시작
            // (카톡 사람목록처럼 클릭하면 닫히는 창 대응)
            StartScrollPick(withLauncher: fromHotkey ? _settings.ShowLauncher : true);
            return;
        }
        bool wasVisible = _launcher.Visible;
        HideLauncher();
        if (wasVisible) await Task.Delay(80);

        if (mode == CaptureMode.FullScreen)
        {
            // 확장 모니터까지 모두 한 장으로
            using var bmp = ScreenGrabber.GrabVirtualScreen();
            Deliver(bmp);
            return;
        }
        StartOverlay(mode, withLauncher: _settings.ShowLauncher);
    }

    private void StartOverlay(CaptureMode mode, bool withLauncher)
    {
        CloseOverlay();
        _frozenVirtual = ScreenGrabber.VirtualScreen;
        _frozen = ScreenGrabber.Grab(_frozenVirtual);
        var fixedRect = new Rectangle(_settings.FixedX, _settings.FixedY, _settings.FixedW, _settings.FixedH);
        var overlay = new CaptureOverlay(_frozen, _frozenVirtual, mode, fixedRect, _settings.GuideColorValue);
        _overlay = overlay;
        if (withLauncher)
        {
            if (!_launcher.Visible) _launcher.PlaceAt(_settings.LauncherLeft, _settings.LauncherTop);
            overlay.KeepBelow = _launcher.Handle;
        }
        overlay.RegionSelected += r => OnRegionSelected(r, overlay.Mode);
        overlay.Cancelled += CancelAll;
        overlay.FixedRectChanged += r =>
        {
            _settings.FixedX = r.X; _settings.FixedY = r.Y;
            _settings.FixedW = r.Width; _settings.FixedH = r.Height;
        };
        overlay.Show();
        if (withLauncher)
        {
            _launcher.SetActiveMode(mode);
            _launcher.Show();
            // 포커스는 그대로, 화면 순서만: 실행창 맨 위 → 그 바로 아래 캡처 화면 (항상 위 팝업보다도 위)
            NativeMethods.RaiseTopmost(_launcher.Handle);
            NativeMethods.RaiseTopmost(overlay.Handle, _launcher.Handle);
        }
        else
        {
            NativeMethods.RaiseTopmost(overlay.Handle);
        }
        // 크기지정만 키보드 입력을 받도록 앞으로 가져옴 (나머지는 원래 창의 포커스를 유지)
        if (mode == CaptureMode.FixedSize) NativeMethods.ForceForeground(overlay.Handle);
        Log.Info($"오버레이 표시: {mode}, 실행창={withLauncher}, 화면={_frozenVirtual}");
    }

    private void CloseOverlay()
    {
        if (_overlay != null)
        {
            var o = _overlay;
            _overlay = null;
            var r = o.FixedScreenRect; // 크기지정 박스 위치/크기 기억
            _settings.FixedX = r.X; _settings.FixedY = r.Y;
            _settings.FixedW = r.Width; _settings.FixedH = r.Height;
            SettingsStore.Save(_settings);
            o.KeepBelow = IntPtr.Zero;
            o.Hide();
            // 오버레이 자신의 마우스 이벤트 안에서 호출될 수 있으므로 닫기는 잠시 뒤에
            _launcher.BeginInvoke(() => { o.Close(); o.Dispose(); });
        }
        var f = _frozen;
        _frozen = null;
        if (f != null) _launcher.BeginInvoke(f.Dispose);
        _launcher.SetActiveMode(null);
    }

    private async void OnRegionSelected(Rectangle r, CaptureMode mode)
    {
        if (mode == CaptureMode.Scroll)
        {
            var screenRect = new Rectangle(r.X + _frozenVirtual.X, r.Y + _frozenVirtual.Y, r.Width, r.Height);
            CancelAll();
            await Task.Delay(100);
            await RunScroll(screenRect);
            return;
        }

        Bitmap bmp2 = null;
        try
        {
            if (_frozen != null) bmp2 = ScreenGrabber.Crop(_frozen, r);
        }
        catch (Exception ex)
        {
            Log.Error("이미지 자르기 실패", ex);
        }
        CancelAll();
        if (bmp2 != null)
        {
            using (bmp2) Deliver(bmp2);
        }
    }

    private void StartScrollPick(bool withLauncher)
    {
        ClosePicker();
        var picker = new ScrollPicker(_settings.GuideColorValue,
            p => _launcher.Visible && _launcher.Bounds.Contains(p));
        _picker = picker;
        picker.Picked += async (r, at) =>
        {
            ClosePicker();
            HideLauncher();
            await Task.Delay(120);
            await RunScroll(r, at);
        };
        picker.Cancelled += CancelAll;
        if (withLauncher)
        {
            if (!_launcher.Visible) _launcher.PlaceAt(_settings.LauncherLeft, _settings.LauncherTop);
            _launcher.SetActiveMode(CaptureMode.Scroll);
            _launcher.Show();
            NativeMethods.RaiseTopmost(_launcher.Handle);
        }
        picker.Show();
    }

    private void ClosePicker()
    {
        var p = _picker;
        if (p == null) return;
        _picker = null;
        p.Cancelled -= CancelAll;
        p.Cancel();
        _launcher.BeginInvoke(() => p.Dispose());
    }

    private async Task RunScroll(Rectangle screenRect, Point? wheelAt = null)
    {
        _busy = true;
        try
        {
            using var bmp = await ScrollCapture.RunAsync(screenRect, wheelAt);
            Deliver(bmp);
        }
        catch (Exception ex)
        {
            Log.Error("스크롤 캡처 실패", ex);
            Balloon("스크롤 캡처 실패", ex.Message, ToolTipIcon.Error);
        }
        finally
        {
            _busy = false;
        }
    }

    private void Deliver(Bitmap bmp)
    {
        if (bmp == null) return;
        var error = CaptureOutput.Deliver(bmp, _settings);
        if (error != null) Balloon(AppInfo.Name, error, ToolTipIcon.Warning);
    }

    // ───────────────────────── 창 열기 ─────────────────────────

    private void OpenSettings()
    {
        if (_settingsOpen) return;
        CancelAll();
        _settingsOpen = true;
        try
        {
            using var f = new SettingsForm(_settings);
            if (f.ShowDialog() == DialogResult.OK)
            {
                _settings = f.Result;
                SettingsStore.Save(_settings);
                SettingsStore.ApplyStartup(_settings.RunAtStartup);
                var failed = _hotkeys.Apply(_settings);
                if (failed.Count > 0)
                    MessageBox.Show("다음 단축키는 다른 프로그램에서 사용 중이라 등록하지 못했습니다:\n\n" + string.Join("\n", failed) +
                                    "\n\n30초마다 다시 시도합니다.", AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        finally
        {
            _settingsOpen = false;
        }
    }

    private void OpenSaveFolder()
    {
        try
        {
            Directory.CreateDirectory(_settings.SaveFolder);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_settings.SaveFolder}\"") { UseShellExecute = true });
        }
        catch { }
    }

    private void ShowHelp()
    {
        CancelAll();
        var keys = string.Join("\n", _settings.Hotkeys.Where(h => h.Enabled).Select(h => $"  {CaptureModeNames.Get(h.Mode)} : {h}"));
        if (_settings.PrintScreenEnabled) keys = $"  PrintScreen : {CaptureModeNames.GetLong(_settings.PrintScreenMode)}\n" + keys;
        MessageBox.Show(
            $"{AppInfo.Name}  버전 {AppInfo.Version}\n\n" +
            "■ 단축키\n" + (string.IsNullOrEmpty(keys) ? "  (없음)" : keys) + "\n\n" +
            "■ 캡처 화면에서\n" +
            "  드래그 : 영역 선택\n  방향키 : 1픽셀 이동\n  Esc / 오른쪽 클릭 : 취소\n\n" +
            "■ 크기지정\n  빨간 박스를 드래그해 옮기고, 모서리를 끌어 크기 조절\n  숫자 상자로도 조절, Enter·더블클릭·[캡처]로 캡처\n  박스 위치와 크기는 기억됩니다.\n\n" +
            "■ 전체화면 : 확장 모니터까지 모두 한 장으로 캡처\n\n" +
            "■ 스크롤 캡처\n  단축키(Ctrl+Shift+S)나 실행창 '스크롤' 버튼 → 커서가 스크롤 모양으로 바뀜\n  찍을 목록에 마우스를 올리면 빨간 테두리 → Enter로 시작\n  (클릭하지 않으므로 카톡 사람목록처럼 클릭하면 닫히는 창도 됩니다)\n  Esc: 대기 중이면 취소, 찍는 중이면 그때까지 찍은 만큼 저장\n\n" +
            "■ 트레이 아이콘(시계 옆)을 왼쪽 클릭하면 실행창이 열리고, 오른쪽 클릭하면 메뉴가 나옵니다.",
            AppInfo.Name + " 도움말", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    // ───────────────────────── 업데이트 ─────────────────────────

    private async Task CheckUpdate(bool manual)
    {
        if (_updateForm != null && !_updateForm.IsDisposed)
        {
            _updateForm.Activate();
            return;
        }
        if (_checkingUpdate) return;
        if (!manual && (_overlay != null || _busy || _settingsOpen))
        {
            _updateTimer.Interval = 60 * 1000; // 캡처 중이면 1분 뒤 다시
            return;
        }
        _checkingUpdate = true;
        UpdateInfo info;
        try
        {
            info = await Updater.CheckAsync();
        }
        catch (Exception ex)
        {
            Log.Error("업데이트 확인 실패", ex);
            if (manual) MessageBox.Show("업데이트를 확인하지 못했습니다.\n인터넷 연결을 확인해 주세요.", AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        finally
        {
            _checkingUpdate = false;
        }
        if (!manual) _updateTimer.Interval = 6 * 60 * 60 * 1000;

        if (info == null)
        {
            if (manual) MessageBox.Show($"최신 버전을 사용하고 있습니다. (버전 {AppInfo.Version})", AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        _updateForm = new UpdateForm(info);
        _updateForm.InstallerStarted += ExitApp;
        _updateForm.FormClosed += (_, _) => _updateForm = null;
        _updateForm.Show();
        NativeMethods.ForceForeground(_updateForm.Handle);
    }

    // ───────────────────────── 기타 ─────────────────────────

    private void Balloon(string title, string text, ToolTipIcon icon = ToolTipIcon.Info)
    {
        try { _tray.ShowBalloonTip(4000, title, text, icon); } catch { }
    }

    private void ExitApp()
    {
        Log.Info("종료");
        try
        {
            ClosePicker();
            CloseOverlay();
            SettingsStore.Save(_settings);
            _updateTimer.Stop();
            _showWait.Unregister(null);
            _hotkeys.Dispose();
            _tray.Visible = false;
            _tray.Dispose();
        }
        catch { }
        ExitThread();
    }
}
