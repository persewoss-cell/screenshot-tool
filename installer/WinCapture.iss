; 윈캡쳐 설치파일 (Inno Setup 6)
; 빌드: ISCC.exe /DMyAppVersion=1.0.0 installer\WinCapture.iss

#ifndef MyAppVersion
  #define MyAppVersion "1.0.0"
#endif
#define MyAppName "윈캡쳐"
#define MyAppExe "WinCapture.exe"

[Setup]
AppId={{8C3B2F7A-5D41-4E2B-9A61-3F0E7C2D9B14}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppName}
AppPublisherURL=https://github.com/persewoss-cell/screenshot-tool
VersionInfoVersion={#MyAppVersion}
; 사용자 폴더에 설치 → 관리자 권한 없이 설치/자동 업데이트 가능
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\WinCapture
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
DisableDirPage=auto
OutputDir=..\dist
OutputBaseFilename=WinCapture-Setup-{#MyAppVersion}
SetupIconFile=..\assets\WinCapture.ico
UninstallDisplayIcon={app}\{#MyAppExe}
UninstallDisplayName={#MyAppName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=force
RestartApplications=no

[Languages]
Name: "korean"; MessagesFile: "Korean.isl"

[Tasks]
Name: "desktopicon"; Description: "바탕화면에 바로가기 만들기"; GroupDescription: "추가 작업:"; Flags: unchecked

[Files]
Source: "..\publish\{#MyAppExe}"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExe}"; Tasks: desktopicon

[Registry]
; 제거할 때 'Windows 시작 시 자동 실행' 항목도 지움
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "WinCapture"; Flags: uninsdeletevalue

[Run]
; 일반 설치: 마지막 화면에서 '윈캡쳐 실행' 선택
Filename: "{app}\{#MyAppExe}"; Description: "{#MyAppName} 실행"; Flags: nowait postinstall skipifsilent
; 자동 업데이트(조용한 설치): 설치가 끝나면 바로 다시 실행
Filename: "{app}\{#MyAppExe}"; Parameters: "--updated"; Flags: nowait; Check: WizardSilent

[UninstallRun]
Filename: "{sys}\taskkill.exe"; Parameters: "/f /im {#MyAppExe}"; Flags: runhidden; RunOnceId: "StopWinCapture"

[UninstallDelete]
Type: filesandordirs; Name: "{localappdata}\WinCapture"
