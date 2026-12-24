# win-quick-controls

데스크톱 모니터 밝기, 소리 출력 장치, 음량을 단축키와 트레이 아이콘으로 바로 바꾸는 작은 Windows 프로그램입니다.

Windows는 외장 모니터에 밝기 슬라이더를 제공하지 않고, 소리 출력 장치를 바꾸려면 설정 창을 여러 번 눌러야 합니다. 이 프로그램은 그 두 가지를 단축키 한 번, 또는 트레이의 작은 창에서 처리합니다.

- 설치 프로그램이나 외부 라이브러리 없이 C# 소스 파일 하나로 되어 있습니다.
- Windows에 기본 포함된 컴파일러로 빌드하므로 Visual Studio나 .NET SDK가 필요 없습니다.
- 관리자 권한 없이 현재 사용자 계정에만 설치됩니다.

## 기능

### 단축키

| 단축키 | 동작 |
|---|---|
| `Ctrl` + `Alt` + `↑` / `↓` | 모든 모니터 밝기 +10 / -10 |
| `Ctrl` + `Alt` + `Shift` + `↑` / `↓` | 마우스 커서가 있는 모니터만 +10 / -10 |
| `Ctrl` + `Alt` + `S` | 소리 출력 장치를 다음 장치로 전환 (예: 스피커 ↔ 헤드셋) |
| `Ctrl` + `Alt` + `B` | 조절 창 열기 / 닫기 |

단축키를 누르면 바뀐 밝기나 장치 이름이 화면 아래쪽에 잠깐 표시됩니다.

### 조절 창

트레이(작업 표시줄 오른쪽 아래)의 해 모양 아이콘을 클릭하거나 `Ctrl` + `Alt` + `B`를 누르면 열립니다.

- **모니터 밝기**: 모니터별 슬라이더와, 전체를 같은 값으로 맞추는 "모두" 슬라이더
- **소리 출력**: 사용 가능한 출력 장치 목록. 고르면 Windows 기본 출력 장치가 바뀝니다.
- **음량**: 현재 기본 출력 장치의 음량 슬라이더. 장치를 바꾸면 그 장치의 음량으로 바뀝니다.

모든 슬라이더 옆에는 숫자 칸이 있어서 0~100 값을 직접 입력할 수 있습니다. 입력한 값은 `Enter`를 누르거나 다른 칸으로 옮기거나 창을 닫을 때 적용됩니다.

창 밖을 클릭하거나 `Esc`를 누르면 닫힙니다. 트레이 아이콘을 우클릭하면 종료 메뉴가 있습니다.

아이콘이 보이지 않으면 작업 표시줄의 `^` 안쪽 숨겨진 아이콘 영역에 있습니다. 작업 표시줄로 끌어다 놓으면 항상 보입니다.

## 요구 사항

- Windows 10 또는 11 (64비트)
- .NET Framework 4.x (Windows 10/11에 기본 포함)
- 밝기 조절: DDC/CI를 지원하는 외장 모니터. 대부분의 모니터가 지원하지만, 모니터 OSD 메뉴에서 DDC/CI가 꺼져 있으면 켜야 합니다.

## 설치

```powershell
git clone https://github.com/Lee2532/win-quick-controls.git
```

```powershell
cd win-quick-controls
```

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1
```

`install.ps1`이 하는 일은 다음과 같습니다.

1. `src\WinQuickControls.cs`를 빌드해 `bin\WinQuickControls.exe`를 만듭니다.
2. 실행 파일을 `%LOCALAPPDATA%\WinQuickControls`에 복사합니다.
3. 로그인할 때 자동으로 실행되도록 현재 사용자의 시작 프로그램에 등록합니다.
4. 프로그램을 실행합니다.

자동 실행 등록을 원하지 않으면 `-NoAutoStart`를 붙입니다.

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1 -NoAutoStart
```

소스를 고친 뒤 다시 `install.ps1`을 실행하면 실행 중인 프로그램을 교체합니다.

### 빌드만 하기

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

`bin\WinQuickControls.exe`가 만들어집니다. 이 파일 하나만 있으면 어디서든 실행할 수 있습니다.

## 제거

```powershell
powershell -ExecutionPolicy Bypass -File .\uninstall.ps1
```

프로그램을 종료하고, 시작 프로그램 등록을 지우고, `%LOCALAPPDATA%\WinQuickControls` 폴더를 삭제합니다. 이 프로그램은 그 밖의 위치에 파일이나 설정을 남기지 않습니다.

## 명령줄 사용

실행 파일에 인자를 주면 창 없이 한 번만 동작하고 끝납니다. 다른 스크립트나 작업 스케줄러에서 쓸 수 있습니다. 결과는 실행 파일과 같은 폴더의 `last.txt`에 기록됩니다.

| 인자 | 동작 |
|---|---|
| `--get` | 현재 밝기 읽기 |
| `--up` / `--down` | 모든 모니터 +10 / -10 |
| `--set 50` | 모든 모니터를 50으로 |
| `--set 40,60` | 모니터별로 지정 (인식된 순서대로) |
| `--audio-list` | 출력 장치 목록 (`*`가 현재 기본 장치) |
| `--audio-next` | 다음 출력 장치로 전환 |
| `--audio-set <장치 ID>` | 지정한 장치로 전환 (ID는 `--audio-list`에 나옵니다) |
| `--audio-volume` | 기본 출력 장치의 현재 음량 읽기 |
| `--audio-volume 30` | 기본 출력 장치의 음량을 30으로 |

## 단축키나 조절 폭 바꾸기

설정 파일은 없고 소스에서 직접 바꿉니다. `src\WinQuickControls.cs`의 `Osd` 클래스에서 다음을 고친 뒤 `install.ps1`을 다시 실행하세요.

- 조절 폭: `const int STEP = 10;`
- 단축키: 생성자의 `Reg(...)` 호출들

## 동작 원리

- **밝기**: 모니터와 직접 통신하는 표준 규격인 DDC/CI를 Windows의 Monitor Configuration API(`dxva2.dll`)로 호출합니다. 모니터 본체 버튼으로 밝기를 바꾸는 것과 같은 효과이며, 화면에 어두운 막을 씌우는 방식이 아닙니다.
- **소리 출력 전환**: Core Audio API로 장치 목록을 읽고, `IPolicyConfig` 인터페이스로 기본 장치를 바꿉니다. 일반 소리, 미디어, 통화용 기본 장치가 함께 바뀝니다.
- **음량**: Core Audio API의 `IAudioEndpointVolume`으로 기본 출력 장치의 마스터 음량을 읽고 씁니다. Windows 음량 믹서의 장치 음량과 같은 값입니다.
- **모니터 이름**: WMI(`WmiMonitorID`)에서 읽습니다.

## 알려진 한계

- 노트북 내장 화면은 DDC/CI를 쓰지 않으므로 밝기 조절 대상에 나타나지 않습니다.
- DDC/CI는 느린 통신이라 조절이 반영되는 데 0.1~0.3초쯤 걸릴 수 있습니다.
- `IPolicyConfig`는 Microsoft가 문서화하지 않은 인터페이스입니다. 오랫동안 바뀌지 않았지만, 이후 Windows 업데이트에서 동작하지 않게 될 가능성이 있습니다.
- 다른 프로그램이 같은 단축키를 먼저 쓰고 있으면 그 단축키는 등록되지 않습니다. 이 경우 실행 파일 폴더의 `error.log`에 등록에 실패한 단축키가 기록됩니다.
- Windows 10, 모니터 2대(DELL U2414H, LG QHD), 출력 장치 2개 환경에서만 확인했습니다.

## 문제 해결

실행 파일 폴더(`%LOCALAPPDATA%\WinQuickControls`)에 기록 파일이 남습니다.

| 파일 | 내용 |
|---|---|
| `app.log` | 시작·종료 기록과 실행 중 발생한 오류 |
| `error.log` | 등록에 실패한 단축키 (실패가 있을 때만 생김) |

프로그램이 어느새 꺼져 있다면 `app.log`를 확인하세요.

- 마지막 줄이 `exited normally`면 트레이 메뉴의 "종료" 등으로 정상 종료된 것입니다.
- `started` 뒤에 종료 기록이 없으면 외부에서 강제 종료된 것입니다. 터미널이나 자동화 도구가 자기가 띄운 프로세스를 함께 정리하는 경우가 대표적입니다. `install.ps1`은 이를 피하려고 프로그램을 탐색기를 통해 실행합니다.

## 파일 구성

| 경로 | 내용 |
|---|---|
| `src\WinQuickControls.cs` | 프로그램 전체 소스 |
| `build.ps1` | 빌드 |
| `install.ps1` | 빌드 + 설치 + 자동 실행 등록 + 실행 |
| `uninstall.ps1` | 제거 |

## 라이선스

[MIT](LICENSE)
