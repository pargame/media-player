# Media Player

동영상과 사진을 한 창에서 보는 Windows용 플레이어입니다. 처음 쓰는 사람도 헤매지 않도록 재생, 정지, 되감기, 배속, 전체 화면 같은 기본 기능만 눈에 띄게 두었고, 동영상 엔진과 사진 디코더는 플러그인으로 분리해서 폴더를 넣고 빼는 것만으로 붙이고 뗄 수 있습니다.

- C# / WPF (.NET 10), x64
- 동영상·음악: [libmpv](https://mpv.io/) 플러그인 (FFmpeg 기반, 하드웨어 디코딩)
- 사진: Windows 이미지 코덱(WIC) 플러그인 (JPEG, PNG, GIF, BMP, TIFF, WebP, HEIC, AVIF 등)

## 사용법

파일을 창에 끌어다 놓거나 열기 버튼(Ctrl+O)으로 엽니다. 실행 파일에 경로를 인자로 넘겨도 열리고, 아래처럼 설치하면 Windows의 기본 앱으로 고를 수 있습니다.

| 키 | 동영상 | 사진 |
|---|---|---|
| Space | 재생 / 일시정지 | |
| ← / → | 5초 뒤로 / 앞으로 | 이전 / 다음 사진 |
| ↑ / ↓, 마우스 휠 | 볼륨 | 휠은 이전 / 다음 사진 |
| PageUp / PageDown | 같은 폴더의 이전 / 다음 파일 | 같은 폴더의 이전 / 다음 파일 |
| `[` / `]`, Backspace | 배속 0.25씩 조절, 원래 속도로 | |
| M | 음소거 | |
| F, F11, Enter, 더블클릭 | 전체 화면 (Esc로 나가기) | 전체 화면 |

이전·다음 파일은 지금 보고 있는 것과 같은 종류(동영상이면 동영상, 사진이면 사진)만 탐색기와 같은 이름 순서로 넘깁니다. 정지 버튼은 영상을 닫지 않고 처음으로 돌려서 멈춥니다.

## 빌드와 실행

.NET 10 SDK가 필요합니다.

```powershell
dotnet build
dotnet run --project src/MediaPlayer.App
```

## 설치와 기본 앱 등록

```powershell
powershell -ExecutionPolicy Bypass -File scripts/install.ps1
```

Release로 게시한 앱을 `%LOCALAPPDATA%\Programs\MediaPlayer`에 복사하고, 시작 메뉴에 바로 가기를 만든 뒤 설정의 기본 앱 화면을 엽니다. 관리자 권한은 필요 없습니다. 다시 실행하면 새로 빌드한 것으로 덮어쓰고, `-Uninstall`을 붙이면 등록과 파일을 모두 지웁니다. 설치 위치는 `-Destination`으로 바꿀 수 있습니다.

등록은 앱이 직접 합니다. `MediaPlayer.exe --register`는 불러온 플러그인들의 `Extensions`를 모아 현재 사용자 레지스트리(HKCU)에 ProgID(`MediaPlayer.Media`, `MediaPlayer.Image`), 확장자별 `OpenWithProgids`, `RegisteredApplications`의 Capabilities를 씁니다. 그래서 플러그인을 더하거나 빼고 다시 등록하면 확장자 목록도 따라 바뀝니다. `--unregister`는 이것을 지웁니다. Windows는 프로그램이 기본 앱을 스스로 정하지 못하게 막아 두었기 때문에, 실제로 기본 앱으로 지정하는 것은 설정 > 앱 > 기본 앱에서 사용자가 고릅니다.

## libmpv

처음 빌드할 때 `scripts/fetch-libmpv.ps1`이 [shinchiro/mpv-winbuild-cmake](https://github.com/shinchiro/mpv-winbuild-cmake) 최신 릴리스에서 x64 범용 `libmpv-2.dll`을 받아 `plugins/MediaPlayer.Plugin.Mpv/native/`에 넣습니다. 받은 빌드 이름은 같은 폴더의 `VERSION.txt`에 남고, 이 폴더는 저장소에 올리지 않습니다. 엔진을 새 버전으로 바꾸려면 `native` 폴더를 지우고 다시 빌드하면 되고, 특정 릴리스로 고정하려면 스크립트를 `-Tag <릴리스 태그>`로 직접 실행합니다.

## 구조

```text
src/
  MediaPlayer.Core/     플러그인 인터페이스 (IPlugin, IVideoBackend, IImageDecoder)
  MediaPlayer.App/      WPF 앱: 창, 조작, 플러그인 로더
plugins/
  MediaPlayer.Plugin.Mpv/       libmpv 동영상 엔진
  MediaPlayer.Plugin.WicImage/  Windows 이미지 코덱 사진 디코더
scripts/
  fetch-libmpv.ps1      libmpv 내려받기
  install.ps1           현재 사용자용 설치·기본 앱 등록
```

앱은 시작할 때 실행 파일 옆의 `plugins\<이름>\<이름>.dll`을 하나씩 읽어서 `IPlugin`을 구현한 공개 클래스를 만듭니다. 플러그인마다 따로 `AssemblyLoadContext`를 쓰기 때문에 플러그인끼리 의존 DLL 버전이 달라도 부딪히지 않고, `MediaPlayer.Core`만 앱과 같은 것을 공유합니다. 네이티브 DLL(예: `libmpv-2.dll`)도 플러그인 폴더 안에서 찾습니다. 파일을 열 때는 확장자를 `Extensions`에 적어 둔 플러그인 중 먼저 불러온 것을 쓰고, 동영상 엔진을 먼저 찾은 뒤 사진 디코더를 찾습니다. 불러오지 못한 플러그인은 첫 화면 아래쪽에 이유와 함께 표시됩니다.

빌드할 때는 앱 프로젝트가 `plugins/*/*.csproj`를 빌드 순서용으로만 참조하고, 빌드나 게시(publish)가 끝나면 각 플러그인 출력 폴더를 앱 출력의 `plugins\<이름>\`으로 복사합니다. 플러그인의 네이티브 DLL은 `None` 항목으로 두면 앱 출력 폴더에도 따라 복사되므로, mpv 플러그인처럼 빌드 후 자기 출력 폴더에만 직접 복사합니다. 그래서 `plugins` 아래에 프로젝트를 추가하면 따로 등록하지 않아도 함께 빌드되고 배포됩니다.

### mpv 플러그인의 스레드 규칙

mpv는 `wid` 옵션으로 받은 창 아래에 자기 스레드에서 자식 창을 만들고, 이 과정에서 UI 스레드에 메시지를 보내 답을 기다립니다. 그래서 UI 스레드가 mpv의 동기 API(`mpv_initialize`, `mpv_get_property`, `mpv_command`, `mpv_terminate_destroy`)를 부르면 서로를 기다리다 멈춥니다. `MpvBackend`는 초기화를 백그라운드 스레드에서 하고, 명령은 모두 `mpv_command_async`로 넣고, 재생 위치·길이·일시정지·끝 도달 여부는 `mpv_observe_property`로 받은 값을 저장해 두었다가 돌려줍니다. 종료할 때는 다른 스레드에서 `mpv_terminate_destroy`를 부르고 끝날 때까지 UI 메시지 펌프를 돌립니다. 이 플러그인을 고칠 때도 UI 스레드에서 mpv를 기다리는 호출을 넣지 않아야 합니다.

영상 영역은 Win32 자식 창이라 WPF 요소를 그 위에 겹쳐 그릴 수 없고, 마우스 입력도 mpv 창이 받습니다. 클릭·더블클릭·휠은 mpv `keybind`로 `script-message`를 보내게 해서 `Clicked`, `DoubleClicked`, `Wheel` 이벤트로 앱에 넘깁니다. 같은 이유로 재생 중인 영상 위에는 파일을 끌어다 놓을 수 없고, 아래 조작 막대에 놓아야 합니다.

## 플러그인 만들기

1. `plugins/MediaPlayer.Plugin.<이름>/`에 클래스 라이브러리를 만들고, 기존 플러그인처럼 `UseWPF`, `EnableDynamicLoading`을 켭니다.
2. `MediaPlayer.Core`를 참조하되 `<Private>false</Private>`와 `<ExcludeAssets>runtime</ExcludeAssets>`를 붙여 Core가 플러그인 폴더에 복사되지 않게 합니다.
3. `IVideoBackend`나 `IImageDecoder`를 구현한 공개 클래스를 매개변수 없는 생성자로 만듭니다.
   - `IImageDecoder.Decode`는 백그라운드 스레드에서 불리므로 `Freeze()`한 이미지를 돌려줘야 합니다.
   - `IVideoBackend`의 이벤트는 어느 스레드에서 올려도 되고, 앱이 UI 스레드로 넘겨서 처리합니다.
4. `dotnet build`를 하면 앱의 `plugins` 폴더에 함께 들어갑니다. 이미 빌드된 앱에 붙일 때는 출력 폴더를 통째로 `plugins\<어셈블리 이름>\`에 넣으면 됩니다.

## 라이선스

[GPL-3.0](LICENSE). 함께 배포되는 libmpv(shinchiro 빌드)는 GPL 구성 요소를 포함합니다.
