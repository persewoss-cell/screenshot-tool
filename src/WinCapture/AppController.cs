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

    private CaptureOverlay _overlay;
    private Bitmap _frozen;
    private Rectangle _frozenVirtual;
    private bool _busy;
    private bool _settingsOpen;
    private CaptureListForm _listForm;
    private UpdateForm _updateForm;
    private bool _checkingUpdate;

    public AppController(string[] args)
    {
        _settings = SettingsStore.Load();
        SettingsStore.ApplyStartup(_settings.RunAtStartup);

        _launcher = new LauncherForm();
        _ = _launcher.Handle; // 핸들을 먼저 만들어 UI 스레드 동기화 컨텍스트 준비
        _launcher.ModeClicked += OnLauncherMode;
        _launcher.CancelClicked += CancelAll;
        _launcher.ListClicked += OpenList;
        _launcher.MenuClicked += ShowLauncherMenu;
        _launcher.CloseRequested += OnLauncherClose;
        _launcher.LocationChanged += (_, _) =>
        {
            if (_launcher.Visible && _launcher.WindowState == FormWindowState.Normal)
            {
                _settings.LauncherX = _launcher.Left;
                _settings.LauncherY = _launcher.Top;
            }
        };

        _tray = new NotifyIcon
        {
            Icon = AppInfo.SmallIcon,
            Text = AppInfo.Name,
            Visible = true,
            ContextMenuStrip = BuildTrayMenu(),
        };
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowLauncher(); };

        _hotkeys = new HotkeyManager();
        _hotkeys.HotkeyPressed += OnHotkey;
        var failed = _hotkeys.Apply(_settings);
        if (failed.Count > 0)
            Balloon("단축키 등록 실패", "다른 프로그램에서 사용 중인 단축키가 있습니다:\n" + string.Join(", ", failed), ToolTipIcon.Warning);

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
        _updateTimer.Start();

        if (args.Contains("--updated"))
            _launcher.BeginInvoke(() => Balloon(AppInfo.Name, $"버전 {AppInfo.Version}(으)로 업데이트되었습니다."));
        else if (!args.Contains("--tray"))
            _launcher.BeginInvoke(ShowLauncher);
    }

    // ───────────────────────── 메뉴 ─────────────────────────

    private ContextMenuStrip BuildTrayMenu()
    {
        var m = new ContextMenuStrip();
        var open = m.Items.Add("실행창 열기", null, (_, _) => ShowLauncher());
        open.Font = new Font(open.Font, FontStyle.Bold);
        m.Items.Add("직접지정 캡처", null, async (_, _) => { await Task.Delay(200); StartCapture(CaptureMode.Region); });
        m.Items.Add("캡처목록", null, (_, _) => OpenList());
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
        var view = new ToolStripMenuItem("캡처 실행창 보기") { Checked = true };
        view.Click += (_, _) => CancelAll();
        var copy = new ToolStripMenuItem("자동 복사") { Checked = _settings.CopyToClipboard };
        copy.Click += (_, _) => { _settings.CopyToClipboard = !_settings.CopyToClipboard; SettingsStore.Save(_settings); };
        var save = new ToolStripMenuItem("자동 저장") { Checked = _settings.AutoSave };
        save.Click += (_, _) => { _settings.AutoSave = !_settings.AutoSave; SettingsStore.Save(_settings); };
        m.Items.Add(view);
        m.Items.Add(copy);
        m.Items.Add(save);
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("환경설정", null, (_, _) => OpenSettings());
        m.Items.Add("업데이트 확인", null, async (_, _) => await CheckUpdate(true));
        m.Items.Add("도움말", null, (_, _) => ShowHelp());
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("종료", null, (_, _) => ExitApp());
        m.Closed += (_, _) => _launcher.BeginInvoke(m.Dispose);
        m.Show(anchor, new Point(0, anchor.Height));
    }

    // ───────────────────────── 실행창 ─────────────────────────

    private async void ShowLauncher()
    {
        if (_busy) return;
        if (_overlay != null)
        {
            _launcher.Show();
            NativeMethods.ForceForeground(_launcher.Handle);
            return;
        }
        if (_settings.OverlayOnLaunch)
        {
            if (_launcher.Visible) { _launcher.Hide(); await Task.Delay(60); }
            else _launcher.PlaceAt(_settings.LauncherX, _settings.LauncherY);
            StartOverlay(CaptureMode.Region, Size.Empty, withLauncher: true);
        }
        else
        {
            if (!_launcher.Visible) _launcher.PlaceAt(_settings.LauncherX, _settings.LauncherY);
            _launcher.SetActiveMode(null);
            _launcher.Show();
            NativeMethods.ForceForeground(_launcher.Handle);
        }
    }

    private void HideLauncher()
    {
        if (_launcher.Visible)
        {
            _launcher.Hide();
            SettingsStore.Save(_settings);
        }
        _launcher.SetActiveMode(null);
    }

    private void OnLauncherClose()
    {
        if (_settings.CloseToTray) CancelAll();
        else ExitApp();
    }

    private void CancelAll()
    {
        CloseOverlay();
        HideLauncher();
    }

    // ───────────────────────── 캡처 ─────────────────────────

    private async void OnLauncherMode(CaptureMode mode)
    {
        if (_busy) return;
        if (_overlay != null)
        {
            // 오버레이가 이미 떠 있으면 같은 정지 화면에서 방식만 바꿈
            switch (mode)
            {
                case CaptureMode.FullScreen:
                {
                    var mon = Screen.FromPoint(Cursor.Position).Bounds;
                    mon.Offset(-_frozenVirtual.X, -_frozenVirtual.Y);
                    OnRegionSelected(mon, CaptureMode.FullScreen);
                    return;
                }
                case CaptureMode.FixedSize:
                {
                    var size = await AskFixedSize(_launcher);
                    if (size == null || _overlay == null) return;
                    _overlay.SetMode(mode, size.Value);
                    break;
                }
                default:
                    _overlay.SetMode(mode, Size.Empty);
                    break;
            }
            _launcher.SetActiveMode(mode);
            return;
        }

        Size fixedSize = Size.Empty;
        if (mode == CaptureMode.FixedSize)
        {
            var size = await AskFixedSize(_launcher);
            if (size == null) return;
            fixedSize = size.Value;
        }
        HideLauncher();
        await Task.Delay(80);
        BeginCapture(mode, fixedSize);
    }

    private void OnHotkey(CaptureMode mode) => StartCapture(mode);

    private async void StartCapture(CaptureMode mode)
    {
        if (_busy || _settingsOpen) return;
        if (_overlay != null)
        {
            OnLauncherMode(mode);
            return;
        }
        Size fixedSize = Size.Empty;
        if (mode == CaptureMode.FixedSize)
        {
            var size = await AskFixedSize(null);
            if (size == null) return;
            fixedSize = size.Value;
        }
        bool wasVisible = _launcher.Visible;
        HideLauncher();
        if (wasVisible) await Task.Delay(80);
        BeginCapture(mode, fixedSize);
    }

    private void BeginCapture(CaptureMode mode, Size fixedSize)
    {
        if (mode == CaptureMode.FullScreen)
        {
            using var bmp = ScreenGrabber.Grab(Screen.FromPoint(Cursor.Position).Bounds);
            Deliver(bmp);
            return;
        }
        StartOverlay(mode, fixedSize, withLauncher: false);
    }

    private void StartOverlay(CaptureMode mode, Size fixedSize, bool withLauncher)
    {
        CloseOverlay();
        _frozenVirtual = ScreenGrabber.VirtualScreen;
        _frozen = ScreenGrabber.Grab(_frozenVirtual);
        _overlay = new CaptureOverlay(_frozen, _frozenVirtual, mode, fixedSize, _settings.GuideColorValue);
        if (withLauncher) _overlay.KeepBelow = _launcher.Handle;
        var overlay = _overlay;
        _overlay.RegionSelected += r => OnRegionSelected(r, overlay.Mode);
        _overlay.Cancelled += CancelAll;
        _overlay.Show();
        if (withLauncher)
        {
            _launcher.SetActiveMode(mode);
            _launcher.Show();
            NativeMethods.ForceForeground(_launcher.Handle);
        }
    }

    private void CloseOverlay()
    {
        if (_overlay != null)
        {
            var o = _overlay;
            _overlay = null;
            o.KeepBelow = IntPtr.Zero;
            o.Hide();
            // 오버레이 자신의 마우스 이벤트 안에서 호출될 수 있으므로 닫기는 잠시 뒤에
            _launcher.BeginInvoke(() => { o.Close(); o.Dispose(); });
        }
        _frozen?.Dispose();
        _frozen = null;
        _launcher.SetActiveMode(null);
    }

    private async void OnRegionSelected(Rectangle r, CaptureMode mode)
    {
        if (mode == CaptureMode.Scroll)
        {
            var screenRect = new Rectangle(r.X + _frozenVirtual.X, r.Y + _frozenVirtual.Y, r.Width, r.Height);
            CancelAll();
            _busy = true;
            try
            {
                await Task.Delay(100);
                using var bmp = await ScrollCapture.RunAsync(screenRect);
                Deliver(bmp);
            }
            catch (Exception ex)
            {
                Balloon("스크롤 캡처 실패", ex.Message, ToolTipIcon.Error);
            }
            finally
            {
                _busy = false;
            }
            return;
        }

        using (var bmp = _frozen != null ? ScreenGrabber.Crop(_frozen, r) : null)
        {
            CancelAll();
            if (bmp != null) Deliver(bmp);
        }
    }

    private void Deliver(Bitmap bmp)
    {
        if (bmp == null) return;
        var (listFull, error) = CaptureOutput.Deliver(bmp, _settings);
        if (error != null) Balloon(AppInfo.Name, error, ToolTipIcon.Warning);
        else if (listFull)
            Balloon("캡처목록이 가득 찼어요", $"캡처목록은 {HistoryStore.MaxItems}개까지 보관됩니다. 캡처목록에서 정리해 주세요.", ToolTipIcon.Warning);
    }

    /// <summary>크기지정 캡처 크기 고르기: 프리셋이 있으면 메뉴, 없으면 직접 입력.</summary>
    private Task<Size?> AskFixedSize(Control anchor)
    {
        var tcs = new TaskCompletionSource<Size?>();
        if (_settings.SizePresets.Count == 0)
        {
            tcs.SetResult(InputSize());
            return tcs.Task;
        }

        var m = new ContextMenuStrip();
        foreach (var p in _settings.SizePresets)
        {
            var preset = p;
            m.Items.Add(p.ToString(), null, (_, _) => tcs.TrySetResult(new Size(preset.Width, preset.Height)));
        }
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("직접 입력...", null, (_, _) => _launcher.BeginInvoke(() => tcs.TrySetResult(InputSize())));
        m.Closed += (_, e) =>
        {
            if (e.CloseReason != ToolStripDropDownCloseReason.ItemClicked) tcs.TrySetResult(null);
            _launcher.BeginInvoke(m.Dispose);
        };
        if (anchor != null && anchor.Visible)
            m.Show(anchor, anchor.PointToClient(Cursor.Position));
        else
            m.Show(Cursor.Position);
        return tcs.Task;
    }

    private Size? InputSize()
    {
        var last = new Size(_settings.LastFixedSize.Width, _settings.LastFixedSize.Height);
        using var f = new SizeInputForm("캡처 크기 지정", last);
        if (f.ShowDialog() != DialogResult.OK) return null;
        _settings.LastFixedSize = new SizePreset { Width = f.Value.Width, Height = f.Value.Height };
        SettingsStore.Save(_settings);
        return f.Value;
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
                    MessageBox.Show("다음 단축키는 다른 프로그램에서 사용 중이라 등록하지 못했습니다:\n\n" + string.Join("\n", failed),
                        AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        finally
        {
            _settingsOpen = false;
        }
    }

    private void OpenList()
    {
        CancelAll();
        if (_listForm == null || _listForm.IsDisposed)
        {
            _listForm = new CaptureListForm(() => _settings);
            _listForm.FormClosed += (_, _) => _listForm = null;
        }
        _listForm.Show();
        if (_listForm.WindowState == FormWindowState.Minimized) _listForm.WindowState = FormWindowState.Normal;
        NativeMethods.ForceForeground(_listForm.Handle);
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
            "  드래그 : 영역 선택\n  방향키 : 마우스 1픽셀 이동\n  Esc / 오른쪽 클릭 : 취소\n\n" +
            "■ 스크롤 캡처\n  스크롤할 영역을 클릭하면 자동으로 내려가며 찍습니다.\n  Esc를 누르면 그때까지 찍은 만큼 저장합니다.\n\n" +
            "■ 트레이 아이콘(시계 옆)을 클릭하면 실행창이 열립니다.",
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
        catch
        {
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
        try
        {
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
