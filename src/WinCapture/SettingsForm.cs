namespace WinCapture;

/// <summary>환경설정. 사용하는 기능만 남겨 둔 구성입니다.</summary>
internal sealed class SettingsForm : DialogBase
{
    public AppSettings Result { get; private set; }

    private AppSettings _s;
    private readonly ListBox _nav;
    private readonly Panel[] _pages;

    // 일반
    private CheckBox _chkOverlay, _chkStartup, _chkTray, _chkClipboard;
    private ComboBox _cmbGuide;
    // 고급
    private ComboBox _cmbFormat;
    private NumericUpDown _numQuality;
    private Label _lblFilePreview;
    private CheckBox _chkAutoSave;
    private TextBox _txtFolder;
    private Button _btnFolder;
    private ListView _lvPresets;
    private Button _btnPresetAdd, _btnPresetDel, _btnPresetEdit;
    private string _filePrefix, _fileFormat;
    // 단축키
    private CheckBox _chkPrt;
    private ComboBox _cmbPrtMode;
    private readonly List<(HotkeyItem item, CheckBox en, CheckBox win, CheckBox ctrl, CheckBox shift, CheckBox alt, ComboBox key)> _hkRows = new();
    // 캡처목록
    private CheckBox _chkConfirmClear, _chkNotifySaveAll, _chkConfirmDelete;

    private static readonly Keys[] HotkeyKeys = BuildKeys();

    private static Keys[] BuildKeys()
    {
        var list = new List<Keys>();
        for (var k = Keys.A; k <= Keys.Z; k++) list.Add(k);
        for (var k = Keys.D0; k <= Keys.D9; k++) list.Add(k);
        for (var k = Keys.F1; k <= Keys.F12; k++) list.Add(k);
        return list.ToArray();
    }

    public SettingsForm(AppSettings current)
    {
        _s = current.Clone();
        SuspendLayout();
        Text = "환경설정";
        ClientSize = new Size(580, 520);
        BackColor = Color.FromArgb(250, 250, 250);

        _nav = Add(this, new ListBox
        {
            DrawMode = DrawMode.OwnerDrawFixed,
            ItemHeight = 30,
            BorderStyle = BorderStyle.FixedSingle,
            IntegralHeight = false,
        }, 12, 12, 124, 452);
        _nav.Items.AddRange(new object[] { "일반 설정", "고급 설정", "단축키 설정", "캡처목록 설정" });
        _nav.DrawItem += DrawNavItem;

        _pages = new Panel[4];
        for (int i = 0; i < 4; i++)
        {
            _pages[i] = Add(this, new Panel { Visible = i == 0, BackColor = BackColor }, 148, 12, 420, 452);
        }
        BuildGeneral(_pages[0]);
        BuildAdvanced(_pages[1]);
        BuildHotkeys(_pages[2]);
        BuildList(_pages[3]);
        _nav.SelectedIndexChanged += (_, _) =>
        {
            for (int i = 0; i < _pages.Length; i++) _pages[i].Visible = i == _nav.SelectedIndex;
        };
        _nav.SelectedIndex = 0;

        var reset = Add(this, MakeButton("기본값으로"), 12, 478, 124, 30);
        reset.Click += (_, _) =>
        {
            if (MessageBox.Show(this, "모든 설정을 기본값으로 되돌릴까요?\n(확인을 눌러야 저장됩니다)", AppInfo.Name,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
            {
                var keepPos = (_s.LauncherX, _s.LauncherY);
                _s = new AppSettings { LauncherX = keepPos.LauncherX, LauncherY = keepPos.LauncherY };
                _s.Normalize();
                LoadValues();
            }
        };
        var ok = Add(this, MakeButton("확인"), 378, 478, 90, 30);
        ok.BackColor = Color.FromArgb(0, 103, 192);
        ok.ForeColor = Color.White;
        ok.FlatStyle = FlatStyle.Flat;
        ok.FlatAppearance.BorderSize = 0;
        ok.Click += (_, _) => OnOk();
        var cancel = Add(this, MakeButton("취소", DialogResult.Cancel), 478, 478, 90, 30);
        CancelButton = cancel;

        ResumeLayout(false);
        PerformLayout();
        LoadValues();
    }

    private void DrawNavItem(object sender, DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        bool sel = (e.State & DrawItemState.Selected) != 0;
        using (var b = new SolidBrush(sel ? Color.FromArgb(225, 238, 252) : Color.White))
            e.Graphics.FillRectangle(b, e.Bounds);
        var icon = e.Index switch { 0 => ToolIcon.Region, 1 => ToolIcon.Menu, 2 => ToolIcon.FullScreen, _ => ToolIcon.List };
        float sz = e.Bounds.Height * 0.55f;
        IconPainter.Draw(e.Graphics, icon, new RectangleF(e.Bounds.X + 8, e.Bounds.Y + (e.Bounds.Height - sz) / 2, sz, sz), Color.FromArgb(50, 50, 50));
        var tr = new Rectangle(e.Bounds.X + (int)(sz + 16), e.Bounds.Y, e.Bounds.Width, e.Bounds.Height);
        TextRenderer.DrawText(e.Graphics, _nav.Items[e.Index].ToString(), _nav.Font, tr, Color.FromArgb(30, 30, 30),
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
    }

    // ───────────── 페이지 구성 ─────────────

    private Label Header(Panel p, string text, int y) =>
        Add(p, new Label { Text = text, AutoSize = true, Font = new Font(Font, FontStyle.Bold) }, 0, y);

    private void Line(Panel p, int y) =>
        Add(p, new Label { BorderStyle = BorderStyle.Fixed3D, AutoSize = false }, 0, y, 415, 2);

    private CheckBox Check(Panel p, string text, int x, int y) =>
        Add(p, new CheckBox { Text = text, AutoSize = true }, x, y);

    private void BuildGeneral(Panel p)
    {
        Header(p, "기본 설정", 4);
        _chkOverlay = Check(p, "실행창을 열 때 화면 오버레이 표시", 6, 28);
        _chkStartup = Check(p, "Windows 시작 시 자동 실행", 6, 52);
        _chkTray = Check(p, "종료버튼 클릭 시 트레이로 최소화", 6, 76);
        Line(p, 106);
        Header(p, "캡처 설정", 116);
        _chkClipboard = Check(p, "캡처한 내용을 항상 클립보드에 복사", 6, 140);
        Add(p, new Label { Text = "캡처 후 결과창은 띄우지 않습니다.", AutoSize = true, ForeColor = Color.Gray }, 24, 164);
        Line(p, 192);
        Header(p, "가이드라인 설정", 202);
        Add(p, new Label { Text = "표시선 색:", AutoSize = true }, 6, 232);
        _cmbGuide = Add(p, new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 20 }, 80, 228, 130);
        foreach (var (n, _) in AppSettings.GuideColors) _cmbGuide.Items.Add(n);
        _cmbGuide.DrawItem += (_, e) =>
        {
            if (e.Index < 0) return;
            e.DrawBackground();
            var (n, c) = AppSettings.GuideColors[e.Index];
            int d = e.Bounds.Height - 6;
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var b = new SolidBrush(c)) e.Graphics.FillEllipse(b, e.Bounds.X + 4, e.Bounds.Y + 3, d, d);
            e.Graphics.DrawEllipse(Pens.Gray, e.Bounds.X + 4, e.Bounds.Y + 3, d, d);
            TextRenderer.DrawText(e.Graphics, n, e.Font, new Point(e.Bounds.X + d + 10, e.Bounds.Y + 2),
                (e.State & DrawItemState.Selected) != 0 ? SystemColors.HighlightText : SystemColors.ControlText);
        };
    }

    private void BuildAdvanced(Panel p)
    {
        Header(p, "이미지 저장 설정", 4);
        Add(p, new Label { Text = "파일 포맷", AutoSize = true }, 6, 34);
        _cmbFormat = Add(p, new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList }, 80, 30, 120);
        _cmbFormat.Items.AddRange(new object[] { "PNG", "JPG", "BMP" });
        _cmbFormat.SelectedIndexChanged += (_, _) =>
        {
            _numQuality.Enabled = _cmbFormat.Text == "JPG";
            UpdateFilePreview();
        };
        Add(p, new Label { Text = "품질", AutoSize = true }, 222, 34);
        _numQuality = Add(p, new NumericUpDown { Minimum = 1, Maximum = 100 }, 262, 30, 70);

        Add(p, new Label { Text = "파일명", AutoSize = true }, 6, 70);
        var btnName = Add(p, MakeButton("파일명 설정"), 80, 64, 120, 28);
        btnName.Click += (_, _) =>
        {
            using var f = new FileNameForm(_filePrefix, _fileFormat, CaptureOutput.Extension(new AppSettings { ImageFormat = _cmbFormat.Text }));
            if (f.ShowDialog(this) == DialogResult.OK)
            {
                _filePrefix = f.Prefix;
                _fileFormat = f.DateFormat;
                UpdateFilePreview();
            }
        };
        _lblFilePreview = Add(p, new Label { AutoSize = true, ForeColor = Color.Gray }, 210, 70);

        Line(p, 104);
        Header(p, "자동저장 설정", 114);
        _chkAutoSave = Check(p, "자동저장 설정 사용", 6, 138);
        _chkAutoSave.CheckedChanged += (_, _) => { _txtFolder.Enabled = _btnFolder.Enabled = _chkAutoSave.Checked; };
        Add(p, new Label { Text = "저장위치", AutoSize = true }, 6, 170);
        _txtFolder = Add(p, new TextBox { ReadOnly = true }, 70, 166, 300);
        _btnFolder = Add(p, MakeButton("..."), 376, 165, 36, 25);
        _btnFolder.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog { SelectedPath = _txtFolder.Text, ShowNewFolderButton = true, Description = "캡처 이미지를 저장할 폴더" };
            if (dlg.ShowDialog(this) == DialogResult.OK) _txtFolder.Text = dlg.SelectedPath;
        };

        Line(p, 204);
        Header(p, "크기지정 캡처 프리셋 설정", 214);
        Add(p, new Label { Text = "자주 사용할 크기지정 캡처 사이즈를 미리 등록할 수 있습니다. (최대 6개)", AutoSize = true }, 0, 238);
        _lvPresets = Add(p, new ListView
        {
            View = View.Details,
            FullRowSelect = true,
            GridLines = true,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            MultiSelect = false,
            HideSelection = false,
        }, 0, 262, 204, 150);
        _lvPresets.Columns.Add("가로", 98);
        _lvPresets.Columns.Add("세로", 98);
        _lvPresets.SelectedIndexChanged += (_, _) => UpdatePresetButtons();
        _btnPresetAdd = Add(p, MakeButton("추가"), 214, 262, 64, 28);
        _btnPresetDel = Add(p, MakeButton("삭제"), 282, 262, 64, 28);
        _btnPresetEdit = Add(p, MakeButton("변경"), 350, 262, 64, 28);
        _btnPresetAdd.Click += (_, _) =>
        {
            using var f = new SizeInputForm("크기 추가", new Size(800, 600));
            if (f.ShowDialog(this) == DialogResult.OK)
            {
                _s.SizePresets.Add(new SizePreset { Width = f.Value.Width, Height = f.Value.Height });
                FillPresets();
            }
        };
        _btnPresetDel.Click += (_, _) =>
        {
            if (_lvPresets.SelectedIndices.Count == 0) return;
            _s.SizePresets.RemoveAt(_lvPresets.SelectedIndices[0]);
            FillPresets();
        };
        _btnPresetEdit.Click += (_, _) =>
        {
            if (_lvPresets.SelectedIndices.Count == 0) return;
            int i = _lvPresets.SelectedIndices[0];
            var cur = _s.SizePresets[i];
            using var f = new SizeInputForm("크기 변경", new Size(cur.Width, cur.Height));
            if (f.ShowDialog(this) == DialogResult.OK)
            {
                _s.SizePresets[i] = new SizePreset { Width = f.Value.Width, Height = f.Value.Height };
                FillPresets();
            }
        };
        _lvPresets.DoubleClick += (_, _) => _btnPresetEdit.PerformClick();
    }

    private void BuildHotkeys(Panel p)
    {
        Header(p, "Print Screen 키 사용", 4);
        _chkPrt = Check(p, "PrintScreen 키를", 6, 32);
        _cmbPrtMode = Add(p, new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList }, 128, 29, 130);
        foreach (CaptureMode m in Enum.GetValues<CaptureMode>()) _cmbPrtMode.Items.Add(CaptureModeNames.GetLong(m));
        Add(p, new Label { Text = "기능으로 사용", AutoSize = true }, 266, 33);
        _chkPrt.CheckedChanged += (_, _) => _cmbPrtMode.Enabled = _chkPrt.Checked;

        Line(p, 66);
        Header(p, "캡처 단축키 설정", 76);
        Add(p, new Label { Text = "캡처 옵션별로 단축키를 지정하거나 끌 수 있습니다.", AutoSize = true }, 0, 98);

        int y = 126;
        foreach (var mode in Enum.GetValues<CaptureMode>())
        {
            var en = Check(p, CaptureModeNames.Get(mode), 6, y);
            var win = Check(p, "윈도 키", 98, y);
            var ctrl = Check(p, "Ctrl", 170, y);
            var shift = Check(p, "Shift", 226, y);
            var alt = Check(p, "Alt", 290, y);
            var key = Add(p, new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList }, 340, y - 3, 72);
            foreach (var k in HotkeyKeys) key.Items.Add(HotkeyItem.KeyName(k));
            var row = (new HotkeyItem { Mode = mode }, en, win, ctrl, shift, alt, key);
            en.CheckedChanged += (_, _) => { win.Enabled = ctrl.Enabled = shift.Enabled = alt.Enabled = key.Enabled = en.Checked; };
            _hkRows.Add(row);
            y += 30;
        }

        Add(p, new Label
        {
            Text = "※ PrintScreen 키가 Windows 캡처 도구를 실행한다면, Windows 설정 > 접근성 > 키보드에서\n   'Print Screen 키를 사용하여 화면 캡처 열기'를 꺼 주세요.",
            AutoSize = true,
            ForeColor = Color.Gray,
        }, 0, y + 14);
    }

    private void BuildList(Panel p)
    {
        Header(p, "최근 캡처 목록", 4);
        _chkConfirmClear = Check(p, "목록 비우기 시 알림창 띄우기", 6, 28);
        _chkNotifySaveAll = Check(p, "목록 이미지 모두 저장 완료 안내창 띄우기", 6, 52);
        _chkConfirmDelete = Check(p, "목록 이미지 삭제 시 알림창 띄우기", 6, 76);
        Add(p, new Label { Text = $"캡처목록은 최근 {HistoryStore.MaxItems}개까지 보관되고, 오래된 이미지는 자동으로 지워집니다.", AutoSize = true, ForeColor = Color.Gray }, 6, 110);
    }

    // ───────────── 값 불러오기 / 저장 ─────────────

    private void LoadValues()
    {
        _chkOverlay.Checked = _s.OverlayOnLaunch;
        _chkStartup.Checked = _s.RunAtStartup;
        _chkTray.Checked = _s.CloseToTray;
        _chkClipboard.Checked = _s.CopyToClipboard;
        _cmbGuide.SelectedIndex = Math.Max(0, Array.FindIndex(AppSettings.GuideColors, c => c.Name == _s.GuideColor));

        _cmbFormat.SelectedItem = _s.ImageFormat;
        _numQuality.Value = Math.Clamp(_s.JpegQuality, 1, 100);
        _numQuality.Enabled = _s.ImageFormat == "JPG";
        _filePrefix = _s.FilePrefix;
        _fileFormat = _s.FileDateFormat;
        UpdateFilePreview();
        _chkAutoSave.Checked = _s.AutoSave;
        _txtFolder.Text = _s.SaveFolder;
        _txtFolder.Enabled = _btnFolder.Enabled = _s.AutoSave;
        FillPresets();

        _chkPrt.Checked = _s.PrintScreenEnabled;
        _cmbPrtMode.SelectedIndex = (int)_s.PrintScreenMode;
        _cmbPrtMode.Enabled = _s.PrintScreenEnabled;
        foreach (var row in _hkRows)
        {
            var h = _s.Hotkeys.First(x => x.Mode == row.item.Mode);
            row.en.Checked = h.Enabled;
            row.win.Checked = h.Win;
            row.ctrl.Checked = h.Ctrl;
            row.shift.Checked = h.Shift;
            row.alt.Checked = h.Alt;
            row.key.SelectedIndex = Math.Max(0, Array.IndexOf(HotkeyKeys, h.Key));
            row.win.Enabled = row.ctrl.Enabled = row.shift.Enabled = row.alt.Enabled = row.key.Enabled = h.Enabled;
        }

        _chkConfirmClear.Checked = _s.ConfirmClearList;
        _chkNotifySaveAll.Checked = _s.NotifySaveAll;
        _chkConfirmDelete.Checked = _s.ConfirmDeleteList;
    }

    private void UpdateFilePreview()
    {
        if (_lblFilePreview == null) return;
        var tmp = new AppSettings { FilePrefix = _filePrefix, FileDateFormat = _fileFormat, ImageFormat = _cmbFormat.Text };
        _lblFilePreview.Text = "예) " + CaptureOutput.MakeFileName(tmp, DateTime.Now) + CaptureOutput.Extension(tmp);
    }

    private void FillPresets()
    {
        _lvPresets.Items.Clear();
        foreach (var p in _s.SizePresets)
            _lvPresets.Items.Add(new ListViewItem(new[] { p.Width.ToString(), p.Height.ToString() }));
        UpdatePresetButtons();
    }

    private void UpdatePresetButtons()
    {
        bool sel = _lvPresets.SelectedIndices.Count > 0;
        _btnPresetAdd.Enabled = _s.SizePresets.Count < 6;
        _btnPresetDel.Enabled = sel;
        _btnPresetEdit.Enabled = sel;
    }

    private void OnOk()
    {
        var hotkeys = new List<HotkeyItem>();
        foreach (var row in _hkRows)
        {
            var h = new HotkeyItem
            {
                Mode = row.item.Mode,
                Enabled = row.en.Checked,
                Win = row.win.Checked,
                Ctrl = row.ctrl.Checked,
                Shift = row.shift.Checked,
                Alt = row.alt.Checked,
                Key = HotkeyKeys[Math.Max(0, row.key.SelectedIndex)],
            };
            if (h.Enabled && !h.Win && !h.Ctrl && !h.Alt)
            {
                _nav.SelectedIndex = 2;
                ShowWarn(this, $"'{CaptureModeNames.Get(h.Mode)}' 단축키에는 윈도 키, Ctrl, Alt 중 하나 이상을 선택해 주세요.");
                return;
            }
            hotkeys.Add(h);
        }
        var dup = hotkeys.Where(h => h.Enabled).GroupBy(h => h.ToString()).FirstOrDefault(g => g.Count() > 1);
        if (dup != null)
        {
            _nav.SelectedIndex = 2;
            ShowWarn(this, $"같은 단축키({dup.Key})가 여러 기능에 지정되어 있습니다.");
            return;
        }
        if (_chkAutoSave.Checked && string.IsNullOrWhiteSpace(_txtFolder.Text))
        {
            _nav.SelectedIndex = 1;
            ShowWarn(this, "자동저장 위치를 선택해 주세요.");
            return;
        }

        _s.OverlayOnLaunch = _chkOverlay.Checked;
        _s.RunAtStartup = _chkStartup.Checked;
        _s.CloseToTray = _chkTray.Checked;
        _s.CopyToClipboard = _chkClipboard.Checked;
        _s.GuideColor = _cmbGuide.Text;
        _s.ImageFormat = _cmbFormat.Text;
        _s.JpegQuality = (int)_numQuality.Value;
        _s.FilePrefix = _filePrefix;
        _s.FileDateFormat = _fileFormat;
        _s.AutoSave = _chkAutoSave.Checked;
        _s.SaveFolder = _txtFolder.Text;
        _s.PrintScreenEnabled = _chkPrt.Checked;
        _s.PrintScreenMode = (CaptureMode)Math.Max(0, _cmbPrtMode.SelectedIndex);
        _s.Hotkeys = hotkeys;
        _s.ConfirmClearList = _chkConfirmClear.Checked;
        _s.NotifySaveAll = _chkNotifySaveAll.Checked;
        _s.ConfirmDeleteList = _chkConfirmDelete.Checked;
        _s.Normalize();

        Result = _s;
        DialogResult = DialogResult.OK;
        Close();
    }
}
