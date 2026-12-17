using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text.Json;

namespace WinCapture;

internal sealed record UpdateInfo(Version Version, string Notes, string DownloadUrl, string FileName, long Size);

/// <summary>GitHub Releases에 올라온 최신 설치파일을 확인하고 내려받습니다.</summary>
internal static class Updater
{
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("WinCapture-Updater", AppInfo.Version.ToString()));
        c.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return c;
    }

    /// <summary>새 버전이 있으면 정보를, 없으면 null을 돌려줍니다.</summary>
    public static async Task<UpdateInfo> CheckAsync()
    {
        var url = $"https://api.github.com/repos/{AppInfo.GitHubOwner}/{AppInfo.GitHubRepo}/releases/latest";
        using var resp = await Http.GetAsync(url);
        if (!resp.IsSuccessStatusCode) return null;
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        var root = doc.RootElement;

        var tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var v)) return null;
        v = new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        if (v <= AppInfo.Version) return null;

        string notes = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
        foreach (var a in root.GetProperty("assets").EnumerateArray())
        {
            var name = a.GetProperty("name").GetString() ?? "";
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                name.Contains("Setup", StringComparison.OrdinalIgnoreCase))
            {
                return new UpdateInfo(v, notes, a.GetProperty("browser_download_url").GetString(), name,
                    a.TryGetProperty("size", out var sz) ? sz.GetInt64() : 0);
            }
        }
        return null;
    }

    public static async Task<string> DownloadAsync(UpdateInfo info, IProgress<int> progress, CancellationToken ct)
    {
        var dir = Path.Combine(Path.GetTempPath(), "WinCaptureUpdate");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, info.FileName);

        using var resp = await Http.GetAsync(info.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        long total = resp.Content.Headers.ContentLength ?? info.Size;
        await using (var src = await resp.Content.ReadAsStreamAsync(ct))
        await using (var dst = File.Create(path))
        {
            var buf = new byte[81920];
            long read = 0;
            int n;
            while ((n = await src.ReadAsync(buf, ct)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), ct);
                read += n;
                if (total > 0) progress?.Report((int)(read * 100 / total));
            }
        }
        return path;
    }

    /// <summary>설치파일을 조용히 실행합니다. 설치가 끝나면 설치파일이 윈캡쳐를 다시 실행합니다.</summary>
    public static void RunInstaller(string path)
    {
        Process.Start(new ProcessStartInfo(path, "/SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS")
        {
            UseShellExecute = true,
        });
    }
}

/// <summary>"새 버전이 있습니다" 팝업.</summary>
internal sealed class UpdateForm : DialogBase
{
    private readonly UpdateInfo _info;
    private readonly ProgressBar _progress;
    private readonly Button _update, _later;
    private readonly Label _status;
    private CancellationTokenSource _cts;

    /// <summary>설치파일 실행 준비가 끝났을 때 (프로그램을 종료해야 함).</summary>
    public event Action InstallerStarted;

    public UpdateForm(UpdateInfo info)
    {
        _info = info;
        SuspendLayout();
        Text = AppInfo.Name + " 업데이트";
        ClientSize = new Size(420, 300);

        Add(this, new PictureBox { Image = AppInfo.Icon.ToBitmap(), SizeMode = PictureBoxSizeMode.Zoom }, 20, 20, 40, 40);
        Add(this, new Label { Text = "새 버전이 나왔어요!", AutoSize = true, Font = new Font(Font.FontFamily, 12f, FontStyle.Bold) }, 72, 18);
        Add(this, new Label { Text = $"현재 버전 {AppInfo.Version}  →  새 버전 {info.Version}", AutoSize = true, ForeColor = Color.FromArgb(70, 70, 70) }, 74, 46);

        var notes = Add(this, new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            BackColor = Color.FromArgb(248, 248, 248),
            Text = string.IsNullOrWhiteSpace(info.Notes) ? "변경 내용이 없습니다." : info.Notes.Replace("\r\n", "\n").Replace("\n", "\r\n"),
        }, 20, 76, 380, 130);
        notes.SelectionStart = 0;

        _status = Add(this, new Label { AutoSize = true, ForeColor = Color.Gray, Text = "업데이트하면 설치 후 자동으로 다시 실행됩니다." }, 20, 214);
        _progress = Add(this, new ProgressBar { Visible = false }, 20, 236, 380, 14);

        _update = Add(this, MakeButton("지금 업데이트"), 204, 258, 110, 30);
        _update.BackColor = Color.FromArgb(0, 103, 192);
        _update.ForeColor = Color.White;
        _update.FlatStyle = FlatStyle.Flat;
        _update.FlatAppearance.BorderSize = 0;
        _later = Add(this, MakeButton("나중에", DialogResult.Cancel), 320, 258, 80, 30);
        _update.Click += async (_, _) => await DoUpdate();
        _later.Click += (_, _) => _cts?.Cancel();
        AcceptButton = _update;
        CancelButton = _later;
        ResumeLayout(false);
        PerformLayout();
    }

    private async Task DoUpdate()
    {
        _update.Enabled = false;
        _progress.Visible = true;
        _status.Text = "새 버전을 내려받는 중...";
        _cts = new CancellationTokenSource();
        try
        {
            var path = await Updater.DownloadAsync(_info, new Progress<int>(p => _progress.Value = Math.Clamp(p, 0, 100)), _cts.Token);
            _status.Text = "설치를 시작합니다...";
            Updater.RunInstaller(path);
            Hide();
            InstallerStarted?.Invoke(); // 프로그램 종료 (설치가 끝나면 설치파일이 다시 실행해 줌)
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _status.Text = "업데이트에 실패했습니다: " + ex.Message;
            _update.Enabled = true;
            _progress.Visible = false;
        }
    }
}
