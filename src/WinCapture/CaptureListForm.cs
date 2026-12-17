using System.Diagnostics;

namespace WinCapture;

/// <summary>최근 캡처 목록 창.</summary>
internal sealed class CaptureListForm : DialogBase
{
    private readonly Func<AppSettings> _settings;
    private readonly ListView _list;
    private readonly ImageList _thumbs;
    private readonly Label _count;

    public CaptureListForm(Func<AppSettings> settings)
    {
        _settings = settings;
        SuspendLayout();
        Text = "캡처목록";
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimizeBox = false;
        MaximizeBox = true;
        TopMost = false;
        ClientSize = new Size(760, 520);
        MinimumSize = new Size(560, 360);

        _thumbs = new ImageList { ColorDepth = ColorDepth.Depth32Bit, ImageSize = new Size(160, 110) };

        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 44,
            Padding = new Padding(8, 8, 8, 4),
            BackColor = Color.FromArgb(248, 248, 248),
        };
        Button B(string text, EventHandler click)
        {
            var b = new Button { Text = text, AutoSize = true, Height = 28, UseVisualStyleBackColor = true, Margin = new Padding(0, 0, 6, 0) };
            b.Click += click;
            bar.Controls.Add(b);
            return b;
        }
        B("복사", (_, _) => CopySelected());
        B("다른 이름으로 저장", (_, _) => SaveSelected());
        B("모두 저장", (_, _) => SaveAll());
        B("열기", (_, _) => OpenSelected());
        B("삭제", (_, _) => DeleteSelected());
        B("목록 비우기", (_, _) => ClearAll());
        _count = new Label { AutoSize = true, ForeColor = Color.Gray, Margin = new Padding(10, 7, 0, 0) };
        bar.Controls.Add(_count);

        _list = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.LargeIcon,
            LargeImageList = _thumbs,
            MultiSelect = true,
            BorderStyle = BorderStyle.None,
        };
        _list.DoubleClick += (_, _) => OpenSelected();
        _list.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Delete) DeleteSelected();
            else if (e.Control && e.KeyCode == Keys.C) CopySelected();
            else if (e.Control && e.KeyCode == Keys.A) foreach (ListViewItem i in _list.Items) i.Selected = true;
        };

        var menu = new ContextMenuStrip();
        menu.Items.Add("복사", null, (_, _) => CopySelected());
        menu.Items.Add("다른 이름으로 저장", null, (_, _) => SaveSelected());
        menu.Items.Add("열기", null, (_, _) => OpenSelected());
        menu.Items.Add("삭제", null, (_, _) => DeleteSelected());
        _list.ContextMenuStrip = menu;

        Controls.Add(_list);
        Controls.Add(bar);
        ResumeLayout(false);
        PerformLayout();

        HistoryStore.Changed += OnHistoryChanged;
        Reload();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        HistoryStore.Changed -= OnHistoryChanged;
        foreach (Image img in _thumbs.Images) img.Dispose();
        _thumbs.Dispose();
        base.OnFormClosed(e);
    }

    private void OnHistoryChanged()
    {
        if (IsDisposed) return;
        if (InvokeRequired) BeginInvoke(Reload); else Reload();
    }

    private void Reload()
    {
        _list.BeginUpdate();
        _list.Items.Clear();
        _thumbs.Images.Clear();
        var files = HistoryStore.List();
        foreach (var f in files)
        {
            try
            {
                using var thumb = MakeThumb(f, _thumbs.ImageSize);
                _thumbs.Images.Add(f, thumb);
                _list.Items.Add(new ListViewItem(HistoryStore.DisplayName(f), f) { Tag = f });
            }
            catch { }
        }
        _list.EndUpdate();
        _count.Text = $"{files.Count} / {HistoryStore.MaxItems}";
    }

    private static Bitmap MakeThumb(string file, Size size)
    {
        using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var src = Image.FromStream(fs, false, false);
        var bmp = new Bitmap(size.Width, size.Height);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.FromArgb(240, 240, 240));
        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
        float scale = Math.Min((float)size.Width / src.Width, (float)size.Height / src.Height);
        scale = Math.Min(scale, 1f);
        int w = Math.Max(1, (int)(src.Width * scale)), h = Math.Max(1, (int)(src.Height * scale));
        g.DrawImage(src, (size.Width - w) / 2, (size.Height - h) / 2, w, h);
        g.DrawRectangle(Pens.Silver, 0, 0, size.Width - 1, size.Height - 1);
        return bmp;
    }

    private List<string> Selected() => _list.SelectedItems.Cast<ListViewItem>().Select(i => (string)i.Tag).ToList();

    private static Bitmap LoadImage(string file)
    {
        using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var img = Image.FromStream(fs);
        return new Bitmap(img);
    }

    private void CopySelected()
    {
        var sel = Selected();
        if (sel.Count == 0) return;
        using var img = LoadImage(sel[0]);
        CaptureOutput.CopyToClipboard(img);
    }

    private void SaveSelected()
    {
        var sel = Selected();
        if (sel.Count == 0) return;
        var s = _settings();
        using var dlg = new SaveFileDialog
        {
            Filter = "PNG 이미지|*.png|JPG 이미지|*.jpg|BMP 이미지|*.bmp",
            FilterIndex = s.ImageFormat switch { "JPG" => 2, "BMP" => 3, _ => 1 },
            FileName = CaptureOutput.MakeFileName(s, DateTime.Now) + CaptureOutput.Extension(s),
            InitialDirectory = Directory.Exists(s.SaveFolder) ? s.SaveFolder : Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        using var img = LoadImage(sel[0]);
        CaptureOutput.SaveImage(img, dlg.FileName, s);
    }

    private void SaveAll()
    {
        var files = _list.SelectedItems.Count > 1 ? Selected() : HistoryStore.List();
        if (files.Count == 0) return;
        var s = _settings();
        using var dlg = new FolderBrowserDialog
        {
            Description = "목록 이미지를 저장할 폴더를 선택하세요",
            SelectedPath = Directory.Exists(s.SaveFolder) ? s.SaveFolder : Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            ShowNewFolderButton = true,
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        int saved = 0;
        foreach (var f in files.AsEnumerable().Reverse())
        {
            try
            {
                using var img = LoadImage(f);
                string name = Path.GetFileNameWithoutExtension(f);
                string ext = CaptureOutput.Extension(s);
                string path = Path.Combine(dlg.SelectedPath, name + ext);
                for (int i = 1; File.Exists(path); i++) path = Path.Combine(dlg.SelectedPath, $"{name}_{i}{ext}");
                CaptureOutput.SaveImage(img, path, s);
                saved++;
            }
            catch { }
        }
        if (s.NotifySaveAll) ShowInfo(this, $"{saved}개의 이미지를 저장했습니다.\n{dlg.SelectedPath}");
    }

    private void OpenSelected()
    {
        var sel = Selected();
        if (sel.Count == 0) return;
        try { Process.Start(new ProcessStartInfo(sel[0]) { UseShellExecute = true }); } catch { }
    }

    private void DeleteSelected()
    {
        var sel = Selected();
        if (sel.Count == 0) return;
        if (_settings().ConfirmDeleteList &&
            MessageBox.Show(this, $"선택한 {sel.Count}개의 이미지를 목록에서 삭제할까요?", AppInfo.Name,
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        HistoryStore.Delete(sel);
    }

    private void ClearAll()
    {
        if (_list.Items.Count == 0) return;
        if (_settings().ConfirmClearList &&
            MessageBox.Show(this, "캡처목록을 모두 비울까요?", AppInfo.Name,
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        HistoryStore.Clear();
    }
}
