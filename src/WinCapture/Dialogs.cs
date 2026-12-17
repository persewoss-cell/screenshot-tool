namespace WinCapture;

/// <summary>대화상자 공통 기본값.</summary>
internal class DialogBase : Form
{
    public DialogBase()
    {
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.CenterScreen;
        Icon = AppInfo.Icon;
        BackColor = Color.White;
    }

    protected T Add<T>(Control parent, T c, int x, int y, int w = -1, int h = -1) where T : Control
    {
        c.Location = new Point(x, y);
        if (w > 0 || h > 0) c.Size = new Size(w > 0 ? w : c.Width, h > 0 ? h : c.Height);
        parent.Controls.Add(c);
        return c;
    }

    protected Button MakeButton(string text, DialogResult result = DialogResult.None)
    {
        var b = new Button { Text = text, DialogResult = result, UseVisualStyleBackColor = true };
        return b;
    }

    protected static void ShowInfo(IWin32Window owner, string text) =>
        MessageBox.Show(owner, text, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Information);

    protected static void ShowWarn(IWin32Window owner, string text) =>
        MessageBox.Show(owner, text, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
}

/// <summary>가로 x 세로 크기 입력.</summary>
internal sealed class SizeInputForm : DialogBase
{
    private readonly NumericUpDown _w, _h;
    public Size Value => new((int)_w.Value, (int)_h.Value);

    public SizeInputForm(string title, Size initial)
    {
        SuspendLayout();
        Text = title;
        ClientSize = new Size(260, 130);
        Add(this, new Label { Text = "가로", AutoSize = true }, 20, 24);
        _w = Add(this, new NumericUpDown { Minimum = 1, Maximum = 20000, Value = Math.Clamp(initial.Width, 1, 20000) }, 60, 20, 70);
        Add(this, new Label { Text = "x", AutoSize = true }, 138, 24);
        Add(this, new Label { Text = "세로", AutoSize = true }, 20, 56);
        _h = Add(this, new NumericUpDown { Minimum = 1, Maximum = 20000, Value = Math.Clamp(initial.Height, 1, 20000) }, 60, 52, 70);
        Add(this, new Label { Text = "픽셀", AutoSize = true, ForeColor = Color.Gray }, 138, 56);
        var ok = Add(this, MakeButton("확인", DialogResult.OK), 80, 92, 80, 28);
        var cancel = Add(this, MakeButton("취소", DialogResult.Cancel), 166, 92, 80, 28);
        AcceptButton = ok;
        CancelButton = cancel;
        ResumeLayout(false);
        PerformLayout();
    }
}

/// <summary>파일명 규칙 설정.</summary>
internal sealed class FileNameForm : DialogBase
{
    private readonly TextBox _prefix;
    private readonly ComboBox _format;
    private readonly Label _preview;
    private readonly string _ext;

    public string Prefix => _prefix.Text;
    public string DateFormat => _format.Text;

    public static readonly string[] Formats =
    {
        "yyyyMMdd_HHmmss",
        "yyyy-MM-dd HH-mm-ss",
        "yyyyMMddHHmmss",
        "yyyy-MM-dd_HHmmss",
        "yyMMdd_HHmmss",
    };

    public FileNameForm(string prefix, string format, string ext)
    {
        _ext = ext;
        SuspendLayout();
        Text = "파일명 설정";
        ClientSize = new Size(380, 190);
        Add(this, new Label { Text = "앞에 붙일 글자", AutoSize = true }, 20, 24);
        _prefix = Add(this, new TextBox { Text = prefix ?? "" }, 120, 20, 230);
        Add(this, new Label { Text = "날짜/시간 형식", AutoSize = true }, 20, 58);
        _format = Add(this, new ComboBox { DropDownStyle = ComboBoxStyle.DropDown }, 120, 54, 230);
        _format.Items.AddRange(Formats);
        _format.Text = string.IsNullOrWhiteSpace(format) ? Formats[0] : format;
        Add(this, new Label { Text = "미리보기", AutoSize = true }, 20, 94);
        _preview = Add(this, new Label { AutoSize = true, ForeColor = Color.FromArgb(0, 102, 204) }, 120, 94);
        Add(this, new Label { Text = "같은 이름이 있으면 뒤에 _1, _2 가 붙습니다.", AutoSize = true, ForeColor = Color.Gray }, 20, 120);
        var ok = Add(this, MakeButton("확인", DialogResult.OK), 190, 150, 80, 28);
        var cancel = Add(this, MakeButton("취소", DialogResult.Cancel), 276, 150, 80, 28);
        AcceptButton = ok;
        CancelButton = cancel;
        _prefix.TextChanged += (_, _) => UpdatePreview();
        _format.TextChanged += (_, _) => UpdatePreview();
        ResumeLayout(false);
        PerformLayout();
        UpdatePreview();
    }

    private void UpdatePreview()
    {
        var s = new AppSettings { FilePrefix = _prefix.Text, FileDateFormat = _format.Text };
        _preview.Text = CaptureOutput.MakeFileName(s, DateTime.Now) + _ext;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (DialogResult == DialogResult.OK)
        {
            try { _ = DateTime.Now.ToString(_format.Text); }
            catch
            {
                ShowWarn(this, "날짜/시간 형식이 올바르지 않습니다.");
                e.Cancel = true;
            }
        }
        base.OnFormClosing(e);
    }
}
