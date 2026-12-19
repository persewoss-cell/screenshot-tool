# 윈캡쳐 (WinCapture)

Windows용 가벼운 화면 캡처 프로그램입니다. 작업표시줄에는 나타나지 않고, 시계 옆 트레이 아이콘으로만 동작합니다.

## 설치

[Releases](https://github.com/persewoss-cell/screenshot-tool/releases/latest)에서 `WinCapture-Setup-x.y.z.exe`를 받아 실행하세요.
관리자 권한 없이 설치되며, 새 버전이 나오면 프로그램이 알아서 업데이트 팝업을 띄웁니다.

## 기능

| 캡처 방식 | 설명 |
|---|---|
| 직접지정 | 드래그로 영역 선택 (가이드라인, 돋보기, 색상 코드 표시) |
| 창 | 마우스를 올린 창을 클릭해서 캡처 |
| 전체화면 | 확장 모니터까지 모든 화면을 한 장으로 |
| 스크롤 | 단축키(Ctrl+Shift+S)나 실행창 버튼 → 마우스를 올린 곳에 빨간 테두리 → Enter로 시작. 자동으로 스크롤하며 긴 이미지로 이어 붙임. 양옆 고정 패널은 빼고 움직이는 부분만 저장 (Esc로 멈춤) |
| 크기지정 | 빨간 박스를 드래그·숫자 입력으로 맞춘 뒤 Enter/더블클릭/[캡처] (위치·크기 기억) |

- 캡처 결과는 **클립보드 복사 + 자동 저장**(기본: `바탕화면\캡쳐`, PNG)됩니다.
- 기본 단축키: `PrintScreen`, `Ctrl+Shift+C` → 직접지정 캡처
- 단축키로 캡처하면 작은 실행창이 화면 왼쪽 위에 같이 떠서 캡처 방식을 바꿀 수 있습니다.
- 문제가 생기면 `%LocalAppData%\WinCapture\log.txt`에 기록이 남습니다.

## 새 버전 배포 방법 (자동 업데이트)

1. `RELEASE_NOTES.md`에 바뀐 내용을 적습니다 (업데이트 팝업에 그대로 표시됨).
2. `version.txt`의 버전을 올립니다 (예: `1.0.2` → `1.0.3`). `src/WinCapture/WinCapture.csproj`의 `<Version>`도 같이 맞춰 둡니다.
3. 커밋해서 푸시하면 GitHub Actions가 실제 Windows에서 UI 테스트를 돌리고,
   **통과하면** 설치파일을 만들어 `v1.0.3` 릴리스로 올립니다.
   사용자 PC의 윈캡쳐가 이를 감지해 업데이트 팝업을 띄웁니다.

## 개발

- C# / WinForms / .NET 10 (`src/WinCapture`)
- 설치파일: Inno Setup 6 (`installer/WinCapture.iss`)
- 빌드: `.github/workflows/build.yml` (브랜치에 푸시하면 테스트용 설치파일이 Actions 아티팩트로 만들어짐)
- 실제 Windows 동작 테스트: `tests/ui-test.ps1` (빌드 워크플로에서 단축키·캡처를 실제 입력으로 확인, 통과해야 릴리스)
