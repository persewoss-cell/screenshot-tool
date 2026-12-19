namespace WinCapture;

/// <summary>"윈캡쳐 실행창" - 캡처 방식을 고르는 작은 툴바 창. 작업표시줄에는 나타나지 않습니다.</summary>
internal sealed class LauncherForm : Form
{
    public event Action<CaptureMode> ModeClicked;
    public event Action CancelClicked;
    public event Action<Control> MenuClicked;
    public event Action CloseRequested;

    private readonly Dictionary<CaptureMode, ToolButton> _modeButtons = new();
    private readonly ToolButton _menuButton;

    public LauncherForm()
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = AppInfo.Name + " 실행창";
        Icon = AppInfo.Icon;
        FormBorderStyle = FormBorderStyle.FixedToolWindow; // 작은 제목줄
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        TopMost = true;
        KeyPreview = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(249, 249, 249);

        var flow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(3),
            Location = new Point(0, 0),
            BackColor = BackColor,
        };

        var cancel = new ToolButton(ToolIcon.Cancel, "취소");
        cancel.Click += (_, _) => CancelClicked?.Invoke();
        flow.Controls.Add(cancel);
        flow.Controls.Add(Separator());

        AddMode(flow, CaptureMode.Region, ToolIcon.Region, "직접지정");
        AddMode(flow, CaptureMode.Window, ToolIcon.Window, "창");
        AddMode(flow, CaptureMode.FullScreen, ToolIcon.FullScreen, "전체화면");
        AddMode(flow, CaptureMode.Scroll, ToolIcon.Scroll, "스크롤");
        AddMode(flow, CaptureMode.FixedSize, ToolIcon.FixedSize, "크기지정");
        flow.Controls.Add(Separator());

        _menuButton = new ToolButton(ToolIcon.Menu, "메뉴");
        _menuButton.Click += (_, _) => MenuClicked?.Invoke(_menuButton);
        flow.Controls.Add(_menuButton);

        Controls.Add(flow);
        ClientSize = flow.PreferredSize;
        ResumeLayout(false);
        PerformLayout();
        ClientSize = flow.PreferredSize;
    }

    private void AddMode(FlowLayoutPanel flow, CaptureMode mode, ToolIcon icon, string text)
    {
        var b = new ToolButton(icon, text);
        b.Click += (_, _) => ModeClicked?.Invoke(mode);
        _modeButtons[mode] = b;
        flow.Controls.Add(b);
    }

    private static Control Separator() => new Panel
    {
        Size = new Size(1, 32),
        Margin = new Padding(3, 5, 3, 5),
        BackColor = Color.FromArgb(220, 220, 220),
    };

    public void SetActiveMode(CaptureMode? mode)
    {
        foreach (var (m, b) in _modeButtons)
        {
            bool active = mode == m;
            if (b.Active != active) { b.Active = active; b.Invalidate(); }
        }
    }

    // 실행창 버튼을 눌러도 원래 창(카톡 팝업 등)의 포커스를 뺏지 않음
    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= (int)NativeMethods.WS_EX_NOACTIVATE;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        NativeMethods.DisableTransitions(Handle);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape)
        {
            CancelClicked?.Invoke();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (WindowState == FormWindowState.Minimized)
        {
            // 작업표시줄에 없으므로 최소화하면 그냥 숨김 (트레이에서 다시 열기)
            WindowState = FormWindowState.Normal;
            CancelClicked?.Invoke();
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            CloseRequested?.Invoke();
            return;
        }
        base.OnFormClosing(e);
    }

    /// <summary>저장된 위치(없으면 커서가 있는 화면의 왼쪽 위)에 띄웁니다.</summary>
    public void PlaceAt(int savedX, int savedY)
    {
        var p = new Point(savedX, savedY);
        bool valid = savedX != int.MinValue && Screen.AllScreens.Any(s => s.WorkingArea.Contains(new Rectangle(p, new Size(40, 40))));
        if (!valid)
        {
            var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
            p = new Point(wa.X + 8, wa.Y + 8);
        }
        Location = p;
    }
}
