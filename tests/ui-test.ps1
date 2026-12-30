# 윈캡쳐 실제 Windows 동작 테스트 (GitHub Actions windows 러너에서 실행)
# 키보드/마우스 입력을 실제로 보내 단축키·캡처 결과를 확인하고, 스크린샷을 남깁니다.
param([string]$Exe)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing, UIAutomationClient, UIAutomationTypes

Add-Type -ReferencedAssemblies System.Drawing, System.Windows.Forms -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

public static class W
{
    [StructLayout(LayoutKind.Sequential)] struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx, dy; public int data; public uint flags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Explicit)] struct U { [FieldOffset(0)] public KEYBDINPUT k; [FieldOffset(0)] public MOUSEINPUT m; }
    [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public U u; }
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
    delegate bool EnumProc(IntPtr h, IntPtr l);

    [DllImport("user32.dll")] static extern uint SendInput(uint n, INPUT[] i, int size);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder sb, int n);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    public static string ForegroundTitle() { var sb = new StringBuilder(256); GetWindowText(GetForegroundWindow(), sb, 256); return sb.ToString(); }
    [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);

    static void SendKey(ushort vk, bool up)
    {
        var i = new INPUT[1];
        i[0].type = 1; i[0].u.k.wVk = vk; i[0].u.k.dwFlags = up ? 2u : 0u;
        if (vk == 0x2C || (vk >= 0x21 && vk <= 0x28)) i[0].u.k.dwFlags |= 1u; // extended
        SendInput(1, i, Marshal.SizeOf(typeof(INPUT)));
    }

    public static void Keys(params int[] vks)
    {
        foreach (var v in vks) { SendKey((ushort)v, false); Thread.Sleep(30); }
        for (int j = vks.Length - 1; j >= 0; j--) { SendKey((ushort)vks[j], true); Thread.Sleep(30); }
    }

    static void Mouse(uint flags)
    {
        var i = new INPUT[1];
        i[0].type = 0; i[0].u.m.flags = flags;
        SendInput(1, i, Marshal.SizeOf(typeof(INPUT)));
    }

    public static void Move(int x, int y) { SetCursorPos(x, y); Thread.Sleep(40); }
    public static void Click(int x, int y) { Move(x, y); Mouse(2); Thread.Sleep(60); Mouse(4); Thread.Sleep(100); }
    public static void DoubleClick(int x, int y) { Move(x, y); Mouse(2); Mouse(4); Thread.Sleep(50); Mouse(2); Mouse(4); Thread.Sleep(150); }

    public static void Drag(int x1, int y1, int x2, int y2)
    {
        Move(x1, y1); Mouse(2); Thread.Sleep(120);
        for (int s = 1; s <= 10; s++) { Move(x1 + (x2 - x1) * s / 10, y1 + (y2 - y1) * s / 10); }
        Thread.Sleep(120); Mouse(4); Thread.Sleep(150);
    }

    public static List<string> Windows()
    {
        var list = new List<string>();
        EnumWindows((h, l) =>
        {
            if (!IsWindowVisible(h)) return true;
            var sb = new StringBuilder(256); GetWindowText(h, sb, 256);
            if (sb.Length == 0) return true;
            RECT r; GetWindowRect(h, out r);
            list.Add(sb + "|" + r.L + "," + r.T + "," + (r.R - r.L) + "," + (r.B - r.T));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    public static int[] Find(string title)
    {
        foreach (var w in Windows())
        {
            var p = w.Split('|');
            if (p[0] == title) { var a = p[1].Split(','); return new[] { int.Parse(a[0]), int.Parse(a[1]), int.Parse(a[2]), int.Parse(a[3]) }; }
        }
        return null;
    }

    public static void Shot(string path)
    {
        var v = System.Windows.Forms.SystemInformation.VirtualScreen;
        using (var b = new Bitmap(v.Width, v.Height))
        {
            using (var g = Graphics.FromImage(b)) g.CopyFromScreen(v.Location, Point.Empty, v.Size);
            b.Save(path);
        }
    }
}
'@

$VK_CTRL = 0x11; $VK_SHIFT = 0x10; $VK_ENTER = 0x0D; $VK_ESC = 0x1B; $VK_PRT = 0x2C
$results = New-Object System.Collections.Generic.List[string]
$failed = 0
$out = Join-Path $env:RUNNER_TEMP 'uitest'
$cap = Join-Path $env:RUNNER_TEMP 'cap'
New-Item -ItemType Directory -Force $out, $cap | Out-Null
$logFile = Join-Path $env:LOCALAPPDATA 'WinCapture\log.txt'
$settingsFile = Join-Path $env:APPDATA 'WinCapture\settings.json'
$vs = [System.Windows.Forms.SystemInformation]::VirtualScreen
Write-Host "화면: $vs"

function Check([string]$name, [bool]$ok, [string]$detail = '') {
    $line = $(if ($ok) { 'PASS' } else { 'FAIL' }) + "  $name  $detail"
    Write-Host $line
    $script:results.Add($line)
    if (-not $ok) { $script:failed++ }
}
function Shot([string]$name) {
    $png = Join-Path $out "$name.png"
    [W]::Shot($png)
    # 결과 파일을 내려받을 수 없는 환경을 위해 작은 JPG를 로그에도 남김
    $img = [System.Drawing.Image]::FromFile($png)
    try {
        $w = [int]($img.Width * 0.6); $h = [int]($img.Height * 0.6)
        $small = New-Object System.Drawing.Bitmap $w, $h
        $g = [System.Drawing.Graphics]::FromImage($small); $g.DrawImage($img, 0, 0, $w, $h); $g.Dispose()
        $codec = [System.Drawing.Imaging.ImageCodecInfo]::GetImageEncoders() | Where-Object { $_.MimeType -eq 'image/jpeg' }
        $ep = New-Object System.Drawing.Imaging.EncoderParameters 1
        $ep.Param[0] = New-Object System.Drawing.Imaging.EncoderParameter ([System.Drawing.Imaging.Encoder]::Quality), 60L
        $ms = New-Object System.IO.MemoryStream
        $small.Save($ms, $codec, $ep); $small.Dispose()
        Write-Host "SHOT-BEGIN $name $([Convert]::ToBase64String($ms.ToArray())) SHOT-END"
    } finally { $img.Dispose() }
}
function Files { @(Get-ChildItem $cap -File | Sort-Object LastWriteTime) }
function WaitFiles([int]$n, [int]$sec = 8) {
    $t = 0; while ((Files).Count -lt $n -and $t -lt $sec * 10) { Start-Sleep -Milliseconds 100; $t++ }
    return (Files).Count -ge $n
}
function LastSize {
    # 저장이 끝날 때까지 기다렸다가 읽음
    for ($i = 0; $i -lt 50; $i++) {
        try {
            $f = (Files)[-1]
            $img = [System.Drawing.Image]::FromFile($f.FullName)
            try { return "$($img.Width)x$($img.Height)" } finally { $img.Dispose() }
        } catch { Start-Sleep -Milliseconds 200 }
    }
    return 'unreadable'
}
function Visible([string]$title) { return $null -ne [W]::Find($title) }
function WaitVisible([string]$title, [bool]$want = $true, [int]$sec = 5) {
    $t = 0; while ((Visible $title) -ne $want -and $t -lt $sec * 10) { Start-Sleep -Milliseconds 100; $t++ }
    return (Visible $title) -eq $want
}
function Hotkey([int]$vk) { [W]::Keys($VK_CTRL, $VK_SHIFT, $vk) }

# ── 테스트용 설정 ──
New-Item -ItemType Directory -Force (Split-Path $settingsFile) | Out-Null
@{
    OverlayOnLaunch = $true; RunAtStartup = $false; CloseToTray = $true; CopyToClipboard = $true; GuideColor = '빨강'
    ImageFormat = 'PNG'; AutoSave = $true; SaveFolder = $cap; FixedW = 300; FixedH = 200
    PrintScreenEnabled = $true; PrintScreenMode = 'Region'; ShowLauncher = $true
    Hotkeys = @(
        @{ Mode = 'Region'; Enabled = $true; Ctrl = $true; Shift = $true; Key = 'C' },
        @{ Mode = 'Window'; Enabled = $true; Ctrl = $true; Shift = $true; Key = 'W' },
        @{ Mode = 'FullScreen'; Enabled = $true; Ctrl = $true; Shift = $true; Key = 'A' },
        @{ Mode = 'Scroll'; Enabled = $true; Ctrl = $true; Shift = $true; Key = 'S' },
        @{ Mode = 'FixedSize'; Enabled = $true; Ctrl = $true; Shift = $true; Key = 'F' }
    )
} | ConvertTo-Json -Depth 5 | Set-Content -Encoding UTF8 $settingsFile

# ── 1. 부팅 직후 재현: 다른 프로그램이 Ctrl+Shift+C 를 먼저 잡고 있다가 35초 뒤 놓음 ──
$marker = Join-Path $out 'blocker.txt'
$blocker = Start-Process powershell -PassThru -WindowStyle Hidden -ArgumentList '-NoProfile', '-Command', @"
Add-Type -Name H -Namespace B -MemberDefinition '[DllImport(\"user32.dll\")] public static extern bool RegisterHotKey(IntPtr h, int id, uint m, uint vk);'
`$ok = [B.H]::RegisterHotKey([IntPtr]::Zero, 1, 6, 0x43)
Set-Content '$marker' "`$ok"
Start-Sleep -Seconds 35
"@
$t = 0; while (-not (Test-Path $marker) -and $t -lt 300) { Start-Sleep -Milliseconds 100; $t++ }
Write-Host "방해 프로그램 Ctrl+Shift+C 선점: $(Get-Content $marker -ErrorAction SilentlyContinue)"
$started = Get-Date
$app = Start-Process $Exe -ArgumentList '--tray', '--no-update', '--test' -PassThru
Start-Sleep -Seconds 6
Check '프로그램 실행 유지' (-not $app.HasExited)
Check '작업표시줄에 안 보이고 실행창도 처음엔 숨김' (-not (Visible '윈캡쳐 실행창'))
$log = Get-Content $logFile -Raw -Encoding UTF8
Check '부팅 재현: Ctrl+Shift+C 겹침 감지' ($log -match '단축키 등록 실패')

# ── 2. PrintScreen → 실행창 + 캡처화면 → 드래그 ──
[W]::Keys($VK_PRT)
$ok = WaitVisible '윈캡쳐 캡처'
Start-Sleep -Milliseconds 500
Shot '01-printscreen'
Check 'PrintScreen → 캡처 화면 표시' $ok
$l = [W]::Find('윈캡쳐 실행창')
Check 'PrintScreen → 실행창도 같이 표시' ($null -ne $l)
if ($l) {
    Check '실행창은 왼쪽 위' ($l[0] -lt 40 -and $l[1] -lt 40) "위치=$($l[0]),$($l[1])"
    Check '실행창 크기 작게' ($l[2] -lt 420 -and $l[3] -lt 100) "크기=$($l[2])x$($l[3])"
}
[W]::Drag(300, 300, 500, 450)
$ok = WaitFiles 1
Check '직접지정 드래그 → 파일 저장' $ok
if ($ok) { $s = LastSize; Check '직접지정 크기 201x151' ($s -eq '201x151') $s }
Check '클립보드에 이미지 복사' ([System.Windows.Forms.Clipboard]::ContainsImage())
Check '캡처 후 캡처화면/실행창 닫힘' ((WaitVisible '윈캡쳐 캡처' $false) -and -not (Visible '윈캡쳐 실행창'))

# ── 3. 전체화면 단축키 → 모든 모니터 ──
Hotkey 0x41
$ok = WaitFiles 2
Check '전체화면 → 파일 저장' $ok
if ($ok) { $s = LastSize; Check '전체화면 = 모든 모니터 크기' ($s -eq "$($vs.Width)x$($vs.Height)") $s }

# ── 4. 크기지정: 박스 모서리 드래그 → Enter ──
Hotkey 0x46
$ok = WaitVisible '윈캡쳐 캡처'
Start-Sleep -Milliseconds 500
Shot '02-fixed-start'
Check '크기지정 → 캡처 화면' $ok
$mon = [System.Windows.Forms.Screen]::FromPoint([System.Windows.Forms.Cursor]::Position).Bounds
$bx = $mon.X + [int](($mon.Width - 300) / 2); $by = $mon.Y + [int](($mon.Height - 200) / 2)
[W]::Drag($bx + 300, $by + 200, $bx + 350, $by + 250)   # 오른쪽 아래 모서리
Start-Sleep -Milliseconds 300
Shot '03-fixed-resized'
[W]::Keys($VK_ENTER)
$ok = WaitFiles 3
Check '크기지정 Enter → 파일 저장' $ok
if ($ok) { $s = LastSize; Check '크기지정 모서리 드래그 → 350x250' ($s -eq '350x250') $s }

# 다시 열면 같은 위치/크기, 숫자 상자로 가로 400 입력
Hotkey 0x46
WaitVisible '윈캡쳐 캡처' | Out-Null
Start-Sleep -Milliseconds 500
Shot '04-fixed-remembered'
$set = Get-Content $settingsFile -Raw -Encoding UTF8 | ConvertFrom-Json
Check '크기지정 박스 기억 (설정 저장)' ($set.FixedW -eq 350 -and $set.FixedH -eq 250 -and $set.FixedX -eq $bx) "$($set.FixedX),$($set.FixedY) $($set.FixedW)x$($set.FixedH)"
$root = [System.Windows.Automation.AutomationElement]::RootElement
$cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, '윈캡쳐 캡처')
$ov = $root.FindFirst([System.Windows.Automation.TreeScope]::Children, $cond)
$edits = $null
if ($ov) {
    $ec = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Edit)
    $edits = $ov.FindAll([System.Windows.Automation.TreeScope]::Descendants, $ec)
}
Check '크기지정 숫자 상자 2개' ($edits -and $edits.Count -ge 2) "$($edits.Count)"
if ($edits -and $edits.Count -ge 2) {
    $r = $edits[0].Current.BoundingRectangle
    [W]::DoubleClick([int]($r.X + $r.Width / 2), [int]($r.Y + $r.Height / 2))
    [System.Windows.Forms.SendKeys]::SendWait('^a400')
    Start-Sleep -Milliseconds 300
    Shot '05-fixed-number'
    [W]::Keys($VK_ENTER)
    $ok = WaitFiles 4
    Check '숫자 상자 입력 후 Enter → 저장' $ok
    if ($ok) { $s = LastSize; Check '숫자 상자 가로 400 → 400x250' ($s -eq '400x250') $s }
} else { [W]::Keys($VK_ESC) }
WaitVisible '윈캡쳐 캡처' $false | Out-Null

# ── 5. 실행창 '전체화면' 버튼 클릭 ──
[W]::Keys($VK_PRT)
WaitVisible '윈캡쳐 실행창' | Out-Null
Start-Sleep -Milliseconds 500
$lc = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, '윈캡쳐 실행창')
$la = $root.FindFirst([System.Windows.Automation.TreeScope]::Children, $lc)
$names = @()
if ($la) {
    $all = $la.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
    foreach ($e in $all) { if ($e.Current.Name) { $names += $e.Current.Name } }
}
Write-Host "실행창 버튼: $($names -join ', ')"
Check '실행창 버튼 구성' (($names -contains '직접지정') -and ($names -contains '창') -and ($names -contains '전체화면') -and ($names -contains '스크롤') -and ($names -contains '크기지정') -and ($names -contains '메뉴') -and -not ($names -contains '단위영역') -and -not ($names -contains '캡처목록')) ($names -join ',')
$bc = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, '전체화면')
$btn = $null; if ($la) { $btn = $la.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $bc) }
if ($btn) {
    $r = $btn.Current.BoundingRectangle
    [W]::Click([int]($r.X + $r.Width / 2), [int]($r.Y + $r.Height / 2))
    $ok = WaitFiles 5
    Check '실행창 전체화면 버튼 → 저장' $ok
    if ($ok) { $s = LastSize; Check '버튼 전체화면 = 모든 모니터 크기' ($s -eq "$($vs.Width)x$($vs.Height)") $s }
} else { Check '실행창 전체화면 버튼 찾기' $false; [W]::Keys($VK_ESC) }
WaitVisible '윈캡쳐 캡처' $false | Out-Null

# ── 6. Esc 취소 ──
[W]::Keys($VK_PRT)
WaitVisible '윈캡쳐 캡처' | Out-Null
[W]::Keys($VK_ESC)
Check 'Esc → 취소' ((WaitVisible '윈캡쳐 캡처' $false) -and (WaitVisible '윈캡쳐 실행창' $false))
Check 'Esc → 파일 안 생김' ((Files).Count -eq 5)

# ── 7. 창 캡처, 스크롤 캡처 (메모장) ──
$txt = Join-Path $out 'long.txt'
(1..400 | ForEach-Object { "줄 $_ " + ('가나다라마바사 ' * 6) }) | Set-Content -Encoding UTF8 $txt
$np = Start-Process notepad $txt -PassThru
Start-Sleep -Seconds 3
$npw = $null
foreach ($w in [W]::Windows()) { if ($w -like '*long*') { $npw = $w } }
Write-Host "메모장: $npw"
if ($npw) {
    $a = ($npw.Split('|')[1]).Split(',') | ForEach-Object { [int]$_ }
    $cx = $a[0] + [int]($a[2] / 2); $cy = $a[1] + [int]($a[3] / 2)
    [W]::Click($a[0] + 200, $a[1] + 12)   # 제목줄을 눌러 메모장을 맨 앞으로
    Start-Sleep -Milliseconds 500
    Hotkey 0x57
    WaitVisible '윈캡쳐 캡처' | Out-Null
    [W]::Move($cx, $cy); Start-Sleep -Milliseconds 400
    Shot '06-window-hover'
    [W]::Click($cx, $cy)
    $ok = WaitFiles 6
    Check '창 캡처 → 저장' $ok
    if ($ok) { $s = LastSize; Check '창 캡처 크기 ≈ 메모장 창' ([math]::Abs([int]$s.Split('x')[0] - $a[2]) -le 20) "$s (창 $($a[2])x$($a[3]))" }

    [W]::Click($cx, $cy)   # 메모장에 포커스
    Start-Sleep -Milliseconds 300
    # 실행창의 '스크롤' 버튼 → 영역 클릭 방식
    [W]::Keys($VK_PRT)
    WaitVisible '윈캡쳐 실행창' | Out-Null
    Start-Sleep -Milliseconds 500
    $la = $root.FindFirst([System.Windows.Automation.TreeScope]::Children, $lc)
    $sb0 = $null
    if ($la) { $sb0 = $la.FindFirst([System.Windows.Automation.TreeScope]::Descendants, (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, '스크롤'))) }
    Check '실행창 스크롤 버튼 찾기' ($null -ne $sb0)
    if ($sb0) { $r = $sb0.Current.BoundingRectangle; [W]::Click([int]($r.X + $r.Width / 2), [int]($r.Y + $r.Height / 2)) }
    Start-Sleep -Milliseconds 300
    [W]::Move($cx, $cy + 40); Start-Sleep -Milliseconds 500
    Shot '07-scroll-hover'
    Check '스크롤 버튼 → 빨간 테두리 대기' ((WaitVisible '윈캡쳐 스크롤 영역') -and (Visible '윈캡쳐 스크롤 안내'))
    Check '스크롤 대기는 정지 화면 없이' (-not (Visible '윈캡쳐 캡처'))
    $fg = [W]::ForegroundTitle()
    Check '스크롤 대기 중 원래 창의 포커스 유지' ($fg -like '*long*') "앞 창: $fg"
    [W]::Keys($VK_ENTER)
    $ok = WaitFiles 7 60
    Check '스크롤 캡처 → 저장' $ok
    if ($ok) { $s = LastSize; Check '스크롤 캡처가 창보다 길게' ([int]$s.Split('x')[1] -gt $a[3] * 2) $s }
    Stop-Process -Id $np.Id -Force -ErrorAction SilentlyContinue
} else { Check '메모장 찾기' $false }

# ── 7-2. 카톡 사람목록 재현: 포커스를 잃으면 닫히는 팝업 + 긴 목록 ──
$popupScript = Join-Path $out 'popup.ps1'
@'
Add-Type -AssemblyName System.Windows.Forms
$f = New-Object Windows.Forms.Form
$f.Text = 'popuptest'; $f.StartPosition = 'Manual'; $f.Location = New-Object Drawing.Point(560, 80); $f.Size = New-Object Drawing.Size(300, 480); $f.TopMost = $true
$lb = New-Object Windows.Forms.ListBox
$lb.Dock = 'Fill'; $lb.IntegralHeight = $false; $lb.Font = New-Object Drawing.Font('Malgun Gothic', 11)
1..300 | ForEach-Object { [void]$lb.Items.Add("사람 $_  홍길동$_") }
$f.Controls.Add($lb)
$lb.Add_MouseMove({ $i = $lb.IndexFromPoint($_.Location); if ($i -ge 0 -and $lb.SelectedIndex -ne $i) { $lb.SelectedIndex = $i } })   # 카톡처럼 마우스 올린 줄 강조
$lb.Add_MouseLeave({ $lb.SelectedIndex = -1 })
$f.Add_Deactivate({ $f.Close() })   # 카톡 팝업처럼 포커스를 잃으면 닫힘
$tm = New-Object Windows.Forms.Timer; $tm.Interval = 15
$tm.Add_Tick({   # 바깥을 마우스로 누르기만 해도 닫힘
    if ([Windows.Forms.Control]::MouseButtons -ne 'None' -and -not $f.Bounds.Contains([Windows.Forms.Cursor]::Position)) { $f.Close() }
})
$f.Add_Shown({ $tm.Start() })
$f.Add_Shown({ $f.Activate(); $lb.Focus() })
[Windows.Forms.Application]::Run($f)
'@ | Set-Content -Encoding UTF8 $popupScript
$pp = Start-Process powershell -PassThru -ArgumentList '-NoProfile', '-STA', '-File', $popupScript
$t = 0; while (-not (Visible 'popuptest') -and $t -lt 100) { Start-Sleep -Milliseconds 100; $t++ }
Start-Sleep -Milliseconds 800
$pr = [W]::Find('popuptest')
if ($pr) {
    [W]::Click($pr[0] + 150, $pr[1] + 200)   # 팝업 안을 클릭해 포커스
    Start-Sleep -Milliseconds 300
    $before = (Files).Count
    [W]::Move($pr[0] + 150, $pr[1] + 250); Start-Sleep -Milliseconds 300
    # Esc 취소
    Hotkey 0x53
    WaitVisible '윈캡쳐 스크롤 안내' | Out-Null
    Start-Sleep -Milliseconds 300
    [W]::Keys($VK_ESC)
    Check '스크롤 대기 Esc → 취소' ((WaitVisible '윈캡쳐 스크롤 안내' $false) -and -not (Visible '윈캡쳐 스크롤 영역'))
    Check '스크롤 대기 Esc → 팝업 유지, 파일 안 생김' ((Visible 'popuptest') -and (Files).Count -eq $before)
    WaitVisible '윈캡쳐 실행창' $false | Out-Null
    # 마우스를 올려 두고 Ctrl+Shift+S → 대기 → Enter
    Hotkey 0x53
    $ok = WaitVisible '윈캡쳐 스크롤 영역'
    Start-Sleep -Milliseconds 400
    Shot '09-popup-wait'
    Check '팝업 재현: 단축키 → 실행창 + 빨간 테두리 대기' ($ok -and (Visible '윈캡쳐 실행창'))
    $br = [W]::Find('윈캡쳐 스크롤 영역')
    if ($br) { Check '팝업 재현: 빨간 테두리가 팝업 목록 위치' ([math]::Abs($br[0] - $pr[0]) -le 20 -and $br[2] -le $pr[2] + 10) "테두리 $($br -join ',') / 팝업 $($pr -join ',')" }
    Check '팝업 재현: 대기 중 팝업 유지' (Visible 'popuptest')
    [W]::Keys($VK_ENTER)
    Start-Sleep -Milliseconds 1500
    Shot '09-popup-scrolling'
    Check '팝업 재현: Enter 뒤 테두리·실행창 숨김' (-not (Visible '윈캡쳐 스크롤 영역') -and -not (Visible '윈캡쳐 실행창'))
    Check '팝업 재현: 스크롤 중에도 팝업 유지' (Visible 'popuptest')
    $ok = WaitFiles ($before + 1) 60
    Check '팝업 재현: 스크롤 캡처 저장' $ok
    if ($ok) {
        $s = LastSize; $sw = [int]$s.Split('x')[0]
        Check '팝업 재현: 목록 끝까지 찍힘 (300명)' ([int]$s.Split('x')[1] -ge 5900) "$s (팝업 $($pr[2])x$($pr[3]))"
        Check '팝업 재현: 뒤 창이 아니라 팝업 목록만' ($sw -le $pr[2]) "$s (팝업 $($pr[2])x$($pr[3]))"
    }
    Check '팝업 재현: 캡처 후에도 팝업 유지' (Visible 'popuptest')
} else { Check '팝업 창 찾기' $false }
Stop-Process -Id $pp.Id -Force -ErrorAction SilentlyContinue

# ── 7-3. 웹페이지 재현: 고정 메뉴바(빨강)·바닥글(파랑) 있는 긴 페이지 (Edge) ──
$html = Join-Path $out 'scrolltest.html'
$rows = (1..250 | ForEach-Object { "<div class=r>줄 $_ &nbsp; 가나다라마바사 아자차카타파하 $_</div>" }) -join "`n"
$side = (1..15 | ForEach-Object { "<p>메뉴 $_</p>" }) -join ''
# Claude 앱처럼: 왼쪽 메뉴(회색 200px)·오른쪽 패널(베이지 150px)은 고정, 가운데만 스크롤
"<html><head><meta charset=utf-8><title>scrolltest</title><style>html,body{margin:0;height:100%;overflow:hidden;font:16px 'Malgun Gothic'} .wrap{display:flex;height:100%} nav{width:200px;background:#dddddd;flex:none} aside{width:150px;background:#f0e6d2;flex:none} main{flex:1;overflow-y:auto;background:#fff} header{position:sticky;top:0;height:60px;background:#ff0000} footer{position:sticky;bottom:0;height:40px;background:#0000ff} .r{height:30px;border-bottom:1px solid #ccc;padding-left:20px} .r:hover{background:#e8e8e8}</style></head><body><div class=wrap><nav>$side</nav><main><header></header>$rows<footer></footer></main><aside>$side</aside></div></body></html>" | Set-Content -Encoding UTF8 $html
$edge = "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe"
if (-not (Test-Path $edge)) { $edge = "$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe" }
$ep = Start-Process $edge -PassThru -ArgumentList "--app=file:///$($html.Replace('\','/'))", '--window-size=760,560', '--window-position=120,80', '--no-first-run', '--no-default-browser-check', "--user-data-dir=$env:RUNNER_TEMP\edge"
$t = 0; while (-not (Visible 'scrolltest') -and $t -lt 200) { Start-Sleep -Milliseconds 100; $t++ }
Start-Sleep -Seconds 3
$er = [W]::Find('scrolltest')
if ($er) {
    $ex = $er[0] + [int]($er[2] / 2); $ey = $er[1] + [int]($er[3] / 2)
    [W]::Click($ex, $ey); Start-Sleep -Milliseconds 300
    $before = (Files).Count
    [W]::Move($ex, $ey); Start-Sleep -Milliseconds 300
    Hotkey 0x53
    WaitVisible '윈캡쳐 스크롤 영역' | Out-Null
    Start-Sleep -Milliseconds 400
    Shot '10-web-wait'
    [W]::Keys($VK_ENTER)
    Start-Sleep -Milliseconds 2500
    Shot '11-web-scrolling'
    $ok = WaitFiles ($before + 1) 90
    Check '웹페이지: 스크롤 캡처 저장' $ok
    if ($ok) {
        $s = LastSize
        $f = (Files)[-1]
        $bmp = New-Object System.Drawing.Bitmap $f.FullName
        $red = 0; $blue = 0; $firstBlue = -1
        for ($y = 0; $y -lt $bmp.Height; $y++) {
            $c = $bmp.GetPixel(8, $y)
            if ($c.R -gt 200 -and $c.G -lt 60 -and $c.B -lt 60) { $red++ }
            if ($c.B -gt 200 -and $c.R -lt 60 -and $c.G -lt 60) { $blue++; if ($firstBlue -lt 0) { $firstBlue = $y } }
        }
        $h = $bmp.Height; $bmp.Dispose()
        $w0 = [int]$s.Split('x')[0]
        Check '웹페이지: 페이지 끝까지 이어짐 (7850px)' ([math]::Abs($h - 7850) -le 40) $s
        Check '웹페이지: 양옆 고정 패널은 빼고 가운데만' ($w0 -lt $er[2] - 300 -and $w0 -gt 300) "$s (창 $($er[2])x$($er[3]))"
        Check '웹페이지: 고정 메뉴바는 한 번만' ($red -ge 40 -and $red -le 80) "빨간 줄 $red px"
        Check '웹페이지: 고정 바닥글은 맨 아래 한 번만' ($blue -ge 25 -and $blue -le 60 -and $firstBlue -gt $h - 80) "파란 줄 $blue px, 시작 $firstBlue / $h"
        Write-Host "웹페이지 결과: $s 빨강 $red 파랑 $blue"
    }
} else { Check 'Edge 창 찾기' $false }
Stop-Process -Id $ep.Id -Force -ErrorAction SilentlyContinue
Get-Process msedge -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue

# ── 7-3b. 웹페이지 안에 스크롤 칸이 2개: 마우스 올린 칸만 따로 ──
$two = Join-Path $out 'twopane.html'
$lr = (1..150 | ForEach-Object { "<div class=r>왼쪽 칸 $_ 가나다라</div>" }) -join "`n"
$rr = (1..200 | ForEach-Object { "<div class=r>오른쪽 칸 $_ 마바사아자</div>" }) -join "`n"
"<html><head><meta charset=utf-8><title>twopane</title><style>html,body{margin:0;height:100%;overflow:hidden;font:15px 'Malgun Gothic'} .wrap{display:flex;height:100%} .p{flex:1;overflow-y:auto;height:100%} #a{background:#f4fff4;border-right:2px solid #888} .r{height:30px;border-bottom:1px solid #ccc;padding-left:16px}</style></head><body><div class=wrap><div class=p id=a>$lr</div><section class=p id=b aria-label=list tabindex=0>$rr</section></div></body></html>" | Set-Content -Encoding UTF8 $two
$ep = Start-Process $edge -PassThru -ArgumentList "--app=file:///$($two.Replace('\','/'))", '--window-size=800,560', '--window-position=100,80', '--no-first-run', '--no-default-browser-check', "--user-data-dir=$env:RUNNER_TEMP\edge3"
$t = 0; while (-not (Visible 'twopane') -and $t -lt 200) { Start-Sleep -Milliseconds 100; $t++ }
Start-Sleep -Seconds 3
$tr = [W]::Find('twopane')
if ($tr) {
    $px = $tr[0] + [int]($tr[2] * 3 / 4); $py = $tr[1] + [int]($tr[3] / 2)
    [W]::Click($px, $py); Start-Sleep -Milliseconds 300
    $before = (Files).Count
    [W]::Move($px, $py); Start-Sleep -Milliseconds 300
    Hotkey 0x53
    WaitVisible '윈캡쳐 스크롤 영역' | Out-Null
    [W]::Move($px + 5, $py + 5); Start-Sleep -Milliseconds 2500
    Shot '10b-twopane-wait'
    $br = [W]::Find('윈캡쳐 스크롤 영역')
    if ($br) { Check '스크롤 칸 2개: 테두리가 오른쪽 칸만' ($br[2] -lt $tr[2] * 0.7 -and $br[0] -gt $tr[0] + $tr[2] * 0.3) "테두리 $($br -join ',') / 창 $($tr -join ',')" }
    [W]::Keys($VK_ENTER)
    $ok = WaitFiles ($before + 1) 120
    Check '스크롤 칸 2개: 저장' $ok
    if ($ok) {
        $s = LastSize; $w2 = [int]$s.Split('x')[0]; $h2 = [int]$s.Split('x')[1]
        Check '스크롤 칸 2개: 오른쪽 칸만 끝까지 (200줄 ≈ 6200px)' ($w2 -lt $tr[2] * 0.7 -and [math]::Abs($h2 - 6200) -le 60) "$s (창 $($tr[2])x$($tr[3]))"
        $f = (Files)[-1]; $bmp = New-Object System.Drawing.Bitmap $f.FullName
        $c = $bmp.GetPixel(4, 10); $bmp.Dispose()
        Check '스크롤 칸 2개: 왼쪽 칸(연두색)은 안 들어감' (-not ($c.G -gt 250 -and $c.R -lt 250)) "왼쪽 위 색 $c"
    }
} else { Check 'twopane 창 찾기' $false }
Stop-Process -Id $ep.Id -Force -ErrorAction SilentlyContinue
Get-Process msedge -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue

# ── 7-4. 카톡 친구목록 재현: 600명(약 4만 px) + 프로필 사진이 늦게 뜸 ──
$lazy = Join-Path $out 'lazytest.html'
$lrows = (1..600 | ForEach-Object { "<div class=r><i></i>친구 $_ 번 &nbsp; 상태메시지 $($_ * 7)</div>" }) -join "`n"
"<html><head><meta charset=utf-8><title>lazytest</title><style>body{margin:0;font:15px 'Malgun Gothic';background:#fff} .r{height:70px;display:flex;align-items:center;gap:16px;padding-left:20px} .r:hover{background:#f2f2f2} i{width:50px;height:50px;border-radius:16px;background:#ddd;flex:none} i.on{background:hsl(var(--h),60%,55%)}</style></head><body>$lrows<script>
const io=new IntersectionObserver(es=>es.forEach(e=>{if(e.isIntersecting){const t=e.target;io.unobserve(t);setTimeout(()=>{t.style.setProperty('--h',(t.dataset.n*37)%360);t.className='on'},500)}}));
document.querySelectorAll('i').forEach((x,n)=>{x.dataset.n=n;io.observe(x)});
</script></body></html>" | Set-Content -Encoding UTF8 $lazy
$ep = Start-Process $edge -PassThru -ArgumentList "--app=file:///$($lazy.Replace('\','/'))", '--window-size=520,600', '--window-position=200,60', '--no-first-run', '--no-default-browser-check', "--user-data-dir=$env:RUNNER_TEMP\edge2"
$t = 0; while (-not (Visible 'lazytest') -and $t -lt 200) { Start-Sleep -Milliseconds 100; $t++ }
Start-Sleep -Seconds 3
$zr = [W]::Find('lazytest')
if ($zr) {
    $zx = $zr[0] + [int]($zr[2] / 2); $zy = $zr[1] + [int]($zr[3] / 2)
    [W]::Click($zx, $zy); Start-Sleep -Milliseconds 300
    $before = (Files).Count
    [W]::Move($zx, $zy); Start-Sleep -Milliseconds 300
    Hotkey 0x53
    WaitVisible '윈캡쳐 스크롤 영역' | Out-Null
    Start-Sleep -Milliseconds 400
    [W]::Keys($VK_ENTER)
    $t0 = Get-Date
    $ok = WaitFiles ($before + 1) 600
    Check '친구목록: 스크롤 캡처 저장' $ok "$([math]::Round(((Get-Date) - $t0).TotalSeconds)) 초"
    if ($ok) {
        $s = LastSize; $h = [int]$s.Split('x')[1]
        Check '친구목록: 600명 끝까지 (약 42000px, 예전 한도 30000 넘음)' ([math]::Abs($h - 42000) -le 80) $s
        $f = (Files)[-1]
        $bmp = New-Object System.Drawing.Bitmap $f.FullName
        $gray = 0
        for ($y = 35; $y -lt $bmp.Height; $y += 70) { $c = $bmp.GetPixel(45, $y); if ($c.R -eq $c.G -and $c.G -eq $c.B -and $c.R -lt 240) { $gray++ } }
        $bmp.Dispose()
        Write-Host "친구목록 결과: $s, 사진 안 뜬 칸 $gray"
    }
    # 찍는 도중 Esc를 짧게 한 번 → 바로 멈추고 저장
    [W]::Click($zx, $zy); [W]::Keys($VK_CTRL, 0x24); Start-Sleep -Seconds 2   # 맨 위로
    $before = (Files).Count
    [W]::Move($zx, $zy); Start-Sleep -Milliseconds 300
    Hotkey 0x53
    WaitVisible '윈캡쳐 스크롤 영역' | Out-Null
    Start-Sleep -Milliseconds 400
    [W]::Keys($VK_ENTER)
    Start-Sleep -Seconds 6
    $escAt = Get-Date
    [W]::Keys($VK_ESC)
    $ok = WaitFiles ($before + 1) 8
    $secs = [math]::Round(((Get-Date) - $escAt).TotalSeconds, 1)
    Check 'Esc 한 번 → 찍는 중 바로 멈추고 저장' $ok "$secs 초"
    if ($ok) { $s = LastSize; Check 'Esc로 멈춘 결과는 중간까지' ([int]$s.Split('x')[1] -lt 30000) $s }
} else { Check 'lazytest 창 찾기' $false }
Stop-Process -Id $ep.Id -Force -ErrorAction SilentlyContinue
Get-Process msedge -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue

# ── 8. 겹쳤던 Ctrl+Shift+C 가 풀린 뒤 다시 등록되는지 (30초 재시도) ──
$wait = 75 - ((Get-Date) - $started).TotalSeconds
if ($wait -gt 0) { Start-Sleep -Seconds ([int]$wait) }
$before = (Files).Count
Hotkey 0x43
$ok = WaitVisible '윈캡쳐 캡처'
Shot '08-ctrl-shift-c-after-retry'
Check '부팅 재현: 겹침 풀린 뒤 Ctrl+Shift+C 동작' $ok
if ($ok) {
    [W]::Drag(200, 200, 400, 300)
    Check 'Ctrl+Shift+C 드래그 → 저장' (WaitFiles ($before + 1))
}

# ── 9. 2분 이상 지난 뒤에도 PrintScreen 동작 (훅 재설치 확인) ──
$wait = 140 - ((Get-Date) - $started).TotalSeconds
if ($wait -gt 0) { Start-Sleep -Seconds ([int]$wait) }
$before = (Files).Count
[W]::Keys($VK_PRT)
$ok = WaitVisible '윈캡쳐 캡처'
Check '2분 후에도 PrintScreen 동작' $ok
if ($ok) { [W]::Drag(250, 250, 350, 350); Check '2분 후 캡처 저장' (WaitFiles ($before + 1)) }

# ── 마무리 ──
Check '프로그램이 계속 실행 중' (-not $app.HasExited)
$log = Get-Content $logFile -Raw -Encoding UTF8
$errs = @(($log -split "`n") | Where-Object { $_ -match '\[ERROR\]' -and $_ -notmatch '단축키 등록 실패' })
Check '오류 기록 없음' ($errs.Count -eq 0) ($errs -join ' / ')
Stop-Process -Id $app.Id -Force -ErrorAction SilentlyContinue
Stop-Process -Id $blocker.Id -Force -ErrorAction SilentlyContinue

Write-Host "===== 윈캡쳐 log.txt ====="
Get-Content $logFile -Encoding UTF8 | ForEach-Object { Write-Host "APPLOG $_" }
Copy-Item $logFile $out -ErrorAction SilentlyContinue
Copy-Item $settingsFile $out -ErrorAction SilentlyContinue
Copy-Item "$cap\*" $out -ErrorAction SilentlyContinue
$results | Set-Content -Encoding UTF8 (Join-Path $out 'results.txt')
Write-Host ""
Write-Host "실패 $failed 건"
if ($failed -gt 0) { exit 1 }
