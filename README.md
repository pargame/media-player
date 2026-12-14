# 뷰어

동영상, 사진, PDF, 한글·Word·마크다운·텍스트 문서를 한 창에서 보고 다른 형식으로 바꿔 저장하며, 문서와 사진에는 도장·서명·로고 그림을 얹어 저장하고, CSV 표는 바로 고쳐 저장할 수 있는 Windows용 뷰어입니다. 처음 쓰는 사람도 헤매지 않도록 재생, 정지, 되감기, 배속, 전체 화면 같은 기본 기능만 눈에 띄게 두었고, 동영상 엔진·사진 디코더·문서 엔진·표 형식은 플러그인으로 분리해서 폴더를 넣고 빼는 것만으로 붙이고 뗄 수 있습니다.

- C# / WPF (.NET 10), x64
- 동영상·음악: [libmpv](https://mpv.io/) 플러그인 (FFmpeg 기반, 하드웨어 디코딩). GIF·MP4 변환도 이 플러그인이 합니다.
- 사진: Windows 이미지 코덱(WIC) 플러그인 (JPEG, PNG, GIF, BMP, TIFF, WebP, HEIC, AVIF 등). 움직이는 GIF도 재생합니다.
- 문서: Windows 내장 PDF 엔진(`Windows.Data.Pdf`) 플러그인, 한글(HWP 5.0·HWPX)·Word(.docx, Word가 있는 PC에서는 .doc도)·마크다운·텍스트 문서를 직접 읽는 문서 플러그인
- 표: CSV·TSV를 읽고 쓰는 플러그인. 앱이 엑셀처럼 고치는 화면을 줍니다.

## 사용법

파일을 창에 끌어다 놓거나 열기 버튼(Ctrl+O)으로 엽니다. 실행 파일에 경로를 인자로 넘겨도 열리고, 아래처럼 설치하면 Windows의 기본 앱으로 고를 수 있습니다.

| 키 | 동영상 | 사진 | 문서 |
|---|---|---|---|
| Space | 재생 / 일시정지 | 움직이는 GIF 멈춤 / 재생 | |
| ← / → | 5초 뒤로 / 앞으로 | 이전 / 다음 사진 | 이전 / 다음 쪽 |
| ↑ / ↓, 마우스 휠 | 볼륨 | 휠은 이전 / 다음 사진 | 휠은 이전 / 다음 쪽 |
| Home / End | | | 첫 쪽 / 마지막 쪽 |
| PageUp / PageDown | 같은 폴더의 이전 / 다음 파일 | 같은 폴더의 이전 / 다음 파일 | 같은 폴더의 이전 / 다음 파일 |
| `[` / `]`, Backspace | 배속 0.25씩 조절, 원래 속도로 | | |
| M | 음소거 | | |
| Ctrl+S | 다른 형식으로 저장 | 다른 형식으로 저장 | 다른 형식으로 저장 |
| F, F11, Enter, 더블클릭 | 전체 화면 (Esc로 나가기) | 전체 화면 | 전체 화면 |

이전·다음 파일은 지금 보고 있는 것과 같은 종류(동영상, 사진, 문서, 표)만 탐색기와 같은 이름 순서로 넘기고, 넘길 파일이 없는 쪽 버튼은 꺼 둡니다. 정지 버튼은 영상을 닫지 않고 처음으로 돌려서 멈춥니다. 문서는 창 크기와 화면 배율에 맞춰 쪽을 다시 그려서, 창을 키우거나 전체 화면으로 바꿔도 글자가 흐려지지 않습니다.

한글 문서는 한글 프로그램 없이 파일을 직접 읽어서 글자 모양(글꼴, 크기, 굵게·기울임·밑줄·취소선, 색), 문단 모양(정렬, 여백, 들여쓰기, 줄 간격), 개요 번호·문단 번호·글머리표, 표(셀 합치기, 테두리, 배경색), 그림, 글상자의 글, 쪽 크기·여백, 다단, 쪽 배경, 머리말·꼬리말(홀짝 쪽 구분 포함), 쪽 번호, 각주·미주를 보여 줍니다. 줄 바꿈과 쪽 나누기는 WPF가 다시 하므로 쪽 경계가 원본과 다를 수 있고, 한컴 글꼴이 없으면 이름에 맞춰 바탕이나 맑은 고딕으로 대신 그립니다. 각주는 쪽 아래가 아니라 구역 끝에, 미주는 문서 끝에 모아서 보여 줍니다. 수식, 도형 모양, 글 앞·뒤에 띄운 개체의 위치는 아직 그리지 않고, 암호가 걸렸거나 배포용으로 저장한 문서는 열지 않습니다.

Word 문서(.docx)도 같은 방식으로 직접 읽어서 스타일 상속, 번호 매기기·글머리표, 표(셀 합치기, 테두리, 배경색, 표 스타일의 테두리), 그림, 글상자의 글, 형광펜, 구역별 쪽 크기·방향·여백·단, 머리말·꼬리말과 쪽 번호 필드, 각주·미주를 보여 줍니다. 떠 있는 그림과 글상자는 위치를 따르지 않고 놓인 문단 자리에 넣고, 첫 쪽 전용 머리말과 변경 내용 추적의 지운 글은 보여 주지 않습니다. 예전 형식 .doc는 직접 읽지 않고, 이 PC에 Microsoft Word가 있을 때만 Word를 화면에 띄우지 않고 불러서 임시 .docx로 바꾼 뒤 읽습니다. Word가 없으면 .docx로 저장해서 열라고 알립니다.

마크다운(.md)은 GitHub에서 보는 모양에 맞춰 A4 쪽으로 나눠 보여 주고, 표·할 일 목록·각주·코드 블록·인용을 그립니다. 그림은 파일 옆에 있는 것과 `data:` 주소만 넣고, 인터넷 주소의 그림은 문서를 열 때 밖으로 요청이 나가지 않도록 내려받지 않고 자리만 글자로 표시합니다. 텍스트 파일(.txt)은 줄마다 문단 하나로 보여 주고, 마크다운과 텍스트 모두 BOM, UTF-8, 한글 Windows의 CP949 순서로 인코딩을 알아냅니다.

### 도장·서명·로고 넣기

문서나 사진을 보면서 조작 막대의 "도장" 버튼을 누르면 오른쪽에 도장 패널이 열립니다. "그림 추가"로 도장, 서명, 로고 그림을 넣어 두면 패널에 계속 남고, 그림을 누르면 지금 쪽 가운데에 놓입니다. 놓은 도장은 끌어서 옮기고, 오른쪽 아래 모서리를 끌어 비율을 지킨 채 크기를 바꾸며, 패널에서 투명도와 기울기, "모든 쪽의 같은 자리에 넣기"를 고릅니다. 투명한 부분이 없는 그림(흰 종이에 찍어 스캔한 도장 등)은 "흰 바탕 지우기"를 켠 채로 놓여서, 흰색은 투명해지고 번진 가장자리는 흰색에서 떨어진 만큼만 남습니다.

| 키·조작 | 하는 일 |
|---|---|
| 끌기 | 도장 옮기기 (모서리 손잡이는 크기 바꾸기) |
| ← ↑ → ↓ | 고른 도장을 1픽셀씩 옮기기 (Shift는 10픽셀). 고른 도장이 없으면 원래대로 쪽 넘기기 |
| Delete | 고른 도장 빼기 |
| Esc | 고른 것 풀기, 한 번 더 누르면 패널 닫기 |

도장은 원본 파일을 건드리지 않습니다. 패널의 저장 버튼이나 저장 메뉴의 "도장 찍은 …" 항목을 누르면 문서는 쪽마다 그림으로 그려 도장을 합친 PDF로, 사진은 PNG·JPG·PDF 중 고른 형식으로 따로 저장합니다. 문서를 PDF로 바꿀 때와 같은 배율로 그리므로 이 PDF의 글자도 고르거나 찾을 수 없습니다. 도장을 넣고 저장하지 않은 채 다른 파일로 넘어가거나 창을 닫으면 저장할지 묻고, 저장을 고르면 저장이 끝난 뒤 넘어가거나 닫습니다. 넣어 둔 그림은 `%LOCALAPPDATA%\<실행 파일 이름>\Stamps`에 복사해 두므로 원본 그림을 옮기거나 지워도 남고, 패널에서 그림을 오른쪽 클릭해 목록에서 뺄 수 있습니다.

### CSV 표 고치기

CSV·TSV를 열면 엑셀처럼 칸이 나뉜 표가 나오고, 행에는 1부터 번호가, 열에는 A, B, C… 이름이 붙습니다. 첫 줄도 머리글로 따로 떼지 않고 1행으로 보여 줘서 그대로 고칠 수 있습니다.

| 키·조작 | 하는 일 |
|---|---|
| 글자 입력, 더블클릭, F2 | 칸 고치기 (Enter로 확정하고 아래로, Tab은 오른쪽으로, Esc는 취소) |
| Ctrl+C / Ctrl+V | 복사 / 붙여넣기. 엑셀·구글 시트에서 복사한 여러 칸도 지금 칸부터 채우고, 모자라면 행·열을 늘립니다 |
| Delete | 고른 칸 내용 지우기 |
| Ctrl+Z / Ctrl+Y | 실행 취소 / 다시 실행 (붙여넣기·지우기처럼 여러 칸을 바꾼 일은 한 번에) |
| Ctrl++ / Ctrl+- | 아래에 행 추가 / 고른 행 삭제 |
| 오른쪽 클릭 | 위·아래 행 추가, 왼쪽·오른쪽 열 추가, 행·열 삭제, 붙여넣기, 내용 지우기, 실행 취소·다시 실행 |
| Ctrl+S / Ctrl+Shift+S | 원본에 저장 / 다른 이름으로 저장 |
| Ctrl+PageUp / Ctrl+PageDown | 같은 폴더의 이전 / 다음 표 |
| F11 | 전체 화면 (편집 중이 아닐 때 Esc로 나가기) |

표에서는 글자·방향키·Enter를 칸 편집에 써야 하므로 동영상·사진용 단축키는 쓰지 않습니다.

저장할 때는 읽을 때 본 인코딩(BOM이 있으면 그대로, 없으면 UTF-8로 읽어 보고 깨지면 한글 Windows의 CP949), 구분자(`.tsv`는 탭, 나머지는 첫 줄에서 쉼표·탭·세미콜론·세로선 중 가장 많은 것), 줄바꿈 방식, 끝 줄바꿈 유무를 그대로 지킵니다. 따옴표는 구분자·따옴표·줄바꿈이 든 칸에만 붙이므로, 원래 필요 없이 따옴표로 감싸 있던 칸은 저장하면 따옴표가 빠집니다. 행마다 칸 수가 달랐던 파일은 가장 긴 행에 맞춰 빈칸을 채워 저장합니다. 저장은 옆에 임시 파일을 먼저 쓰고 바꿔 끼우므로 도중에 실패해도 원본이 깨지지 않습니다. 고친 뒤 저장하지 않고 다른 파일로 넘어가거나 창을 닫으면 저장할지 묻고, 제목 옆의 `*`와 상태 줄의 "저장 안 함"으로 저장하지 않은 변경이 있다는 것을 보여 줍니다.

### 다른 형식으로 저장

조작 막대의 저장 버튼(동영상·사진·문서에서는 Ctrl+S도)을 누르면 지금 보는 파일에 맞는 항목만 나옵니다. 도장을 넣은 문서·사진이면 맨 위에 도장 찍은 결과를 저장하는 항목이 더 나옵니다.

| 보고 있는 것 | 저장할 수 있는 것 |
|---|---|
| 동영상 | 지금 위치부터 5초·10초를 GIF로, MP4가 아닌 동영상은 MP4로 |
| 움직이는 GIF | MP4 |
| 사진 | JPG, PNG, 이 사진 한 장 또는 같은 폴더의 사진 전부를 PDF 하나로 |
| PDF | 지금 쪽을 PNG·JPG로, 모든 쪽을 고른 폴더에 PNG로 |
| 한글·Word·마크다운·텍스트 문서 | PDF와 같은 항목에 더해, 모든 쪽을 PDF 하나로 |
| 표 | 원본에 저장, 다른 이름으로 저장 |

GIF는 장면 전체에서 고른 256색 팔레트로 만들고, 초당 장면 수와 최대 가로 크기는 `MpvEncoder`의 상수가 정합니다. 사진을 PDF로 묶을 때는 사진 한 장이 한 쪽이 되고, 쪽 크기는 사진을 96dpi로 본 크기입니다. 문서 쪽을 사진으로 저장하거나 PDF가 아닌 문서를 PDF로 바꿀 때는 `MainWindow`의 `PageExportScale` 배율로 쪽을 그림으로 그려 넣으므로, 이렇게 만든 PDF 안의 글자는 고르거나 찾을 수 없습니다. 변환은 한 번에 하나씩 돌고, 진행률과 결과는 아래 상태 줄에 나옵니다.

## 빌드와 실행

.NET 10 SDK가 필요합니다.

```powershell
dotnet build
dotnet run --project src/MediaPlayer.App
```

## 설치와 기본 앱 등록

다른 PC에는 [GitHub 릴리스](https://github.com/pargame/media-player/releases)의 `Viewer-<버전>-win-x64.zip`을 받아 압축을 풀고 `install.cmd`를 더블클릭하면 설치됩니다. .NET 런타임까지 들어 있어서 따로 설치할 것이 없고, 서명하지 않은 파일이라 처음 실행할 때 "Windows의 PC 보호" 창이 나오면 [추가 정보] → [실행]을 누릅니다. 제거는 설정 > 앱 > 설치된 앱에서 합니다.

소스에서 바로 설치하려면 아래처럼 실행합니다.

```powershell
powershell -ExecutionPolicy Bypass -File scripts/install.ps1
```

어느 쪽이든 `scripts/install.ps1`이 앱을 `%LOCALAPPDATA%\Programs\MediaPlayer`에 복사하고, 시작 메뉴 바로 가기와 설정 > 앱의 제거 항목을 만든 뒤 처음 설치할 때만 설정의 기본 앱 화면을 엽니다. 관리자 권한은 필요 없습니다. 소스에서 실행하면 Release로 게시해서 넣고, 릴리스 zip에서는 `-Source`로 받은 앱 폴더를 그대로 넣으면서 인터넷에서 받은 파일 표시(Zone.Identifier)를 지웁니다. 다시 실행하면 덮어쓰고(설치된 뷰어가 켜져 있으면 닫습니다), `-Uninstall`을 붙이면 등록과 파일을 모두 지웁니다. 설치 위치는 `-Destination`으로 바꿀 수 있습니다.

### 릴리스 만들기

```powershell
powershell -ExecutionPolicy Bypass -File scripts/package.ps1
gh release create v<버전> dist/Viewer-<버전>-win-x64.zip
```

버전은 `Directory.Build.props`의 `Version`을 올려서 정하고, 태그는 `v<버전>`으로 맞춥니다. `package.ps1`은 그 버전으로 런타임 포함(self-contained, win-x64) 게시를 해서 `dist/`에 zip을 만듭니다. zip에는 `install.cmd`, 사람용 안내 `README.txt`(`scripts/release-readme.txt`), 앱 폴더 `app/`이 들어 있고, 나중에 설정 > 앱에서 제거할 수 있도록 `app/`에 `install.ps1`도 함께 넣습니다.

등록은 앱이 직접 합니다. `MediaPlayer.exe --register`는 불러온 플러그인들의 `Extensions`를 모아 현재 사용자 레지스트리(HKCU)에 ProgID(`MediaPlayer.Media`, `MediaPlayer.Image`, `MediaPlayer.Document`, `MediaPlayer.Table`), 확장자별 `OpenWithProgids`, `RegisteredApplications`의 Capabilities를 씁니다. 그래서 플러그인을 더하거나 빼고 다시 등록하면 확장자 목록도 따라 바뀝니다. `--unregister`는 이것을 지웁니다. Windows는 프로그램이 기본 앱을 스스로 정하지 못하게 막아 두었기 때문에, 실제로 기본 앱으로 지정하는 것은 설정 > 앱 > 기본 앱에서 사용자가 고릅니다.

## libmpv

처음 빌드할 때 `scripts/fetch-libmpv.ps1`이 [shinchiro/mpv-winbuild-cmake](https://github.com/shinchiro/mpv-winbuild-cmake) 최신 릴리스에서 x64 범용 `libmpv-2.dll`을 받아 `plugins/MediaPlayer.Plugin.Mpv/native/`에 넣습니다. 받은 빌드 이름은 같은 폴더의 `VERSION.txt`에 남고, 이 폴더는 저장소에 올리지 않습니다. 엔진을 새 버전으로 바꾸려면 `native` 폴더를 지우고 다시 빌드하면 되고, 특정 릴리스로 고정하려면 스크립트를 `-Tag <릴리스 태그>`로 직접 실행합니다.

## 구조

```text
src/
  MediaPlayer.Core/     플러그인 인터페이스
  MediaPlayer.App/      WPF 앱: 창, 조작, 변환 메뉴, 표 편집(TableEditor), 도장 넣기(Stamps), PDF 쓰기, 플러그인 로더, 기본 앱 등록
plugins/
  MediaPlayer.Plugin.Mpv/       libmpv 동영상 엔진(MpvBackend)과 변환기(MpvEncoder)
  MediaPlayer.Plugin.WicImage/  Windows 이미지 코덱 사진 디코더(움직이는 GIF 포함)
  MediaPlayer.Plugin.Pdf/       Windows 내장 PDF 엔진
  MediaPlayer.Plugin.Csv/       CSV·TSV 읽기·쓰기(인코딩·구분자 자동 판별, 원래 형식대로 저장)
  MediaPlayer.Plugin.Documents/ 문서 읽기: 한글(HwpReader, HwpxReader), Word(DocxReader), 마크다운·텍스트(MarkdownReader)를
                                공통 모델(Model)로 모아 FlowDocument로 배치(FlowBuilder, LaidOutDocument)
scripts/
  fetch-libmpv.ps1      libmpv 내려받기
  install.ps1           현재 사용자용 설치·기본 앱 등록·제거(소스 빌드 또는 릴리스 zip)
  package.ps1           다른 PC용 릴리스 zip 만들기
  release-readme.txt    릴리스 zip에 넣는 설치 안내
```

앱은 시작할 때 실행 파일 옆의 `plugins\<이름>\<이름>.dll`을 하나씩 읽어서 `IPlugin`을 구현한 공개 클래스를 만듭니다. 플러그인마다 따로 `AssemblyLoadContext`를 쓰기 때문에 플러그인끼리 의존 DLL 버전이 달라도 부딪히지 않고, `MediaPlayer.Core`만 앱과 같은 것을 공유합니다. 네이티브 DLL(예: `libmpv-2.dll`)도 플러그인 폴더 안에서 찾습니다. 파일을 열 때는 확장자를 `Extensions`에 적어 둔 플러그인 중 먼저 불러온 것을 쓰고, 동영상 엔진 → 사진 디코더 → 문서 엔진 → 표 형식 순서로 찾습니다. 불러오지 못한 플러그인은 첫 화면 아래쪽에 이유와 함께 표시됩니다.

빌드할 때는 앱 프로젝트가 `plugins/*/*.csproj`를 빌드 순서용으로만 참조하고, 빌드나 게시(publish)가 끝나면 각 플러그인 출력 폴더를 앱 출력의 `plugins\<이름>\`으로 복사합니다. 플러그인의 네이티브 DLL은 `None` 항목으로 두면 앱 출력 폴더에도 따라 복사되므로, mpv 플러그인처럼 빌드 후 자기 출력 폴더에만 직접 복사합니다. 이 참조에는 `SkipGetTargetFrameworkProperties`를 붙여 두어서, PDF 플러그인처럼 Windows SDK 버전이 붙은 대상 프레임워크를 쓰는 플러그인도 함께 빌드됩니다. 또 앱을 런타임 포함으로 게시해도 플러그인은 앱의 런타임을 같이 쓰므로, 플러그인 참조와 플러그인 파일 수집에서는 `RuntimeIdentifier`·`SelfContained`를 빼서 플러그인 폴더마다 런타임이 복사되지 않게 합니다. 그래서 `plugins` 아래에 프로젝트를 추가하면 따로 등록하지 않아도 함께 빌드되고 배포됩니다.

### mpv 플러그인의 스레드 규칙

mpv는 `wid` 옵션으로 받은 창 아래에 자기 스레드에서 자식 창을 만들고, 이 과정에서 UI 스레드에 메시지를 보내 답을 기다립니다. 그래서 UI 스레드가 mpv의 동기 API(`mpv_initialize`, `mpv_get_property`, `mpv_command`, `mpv_terminate_destroy`)를 부르면 서로를 기다리다 멈춥니다. `MpvBackend`는 초기화를 백그라운드 스레드에서 하고, 명령은 모두 `mpv_command_async`로 넣고, 재생 위치·길이·일시정지·끝 도달 여부는 `mpv_observe_property`로 받은 값을 저장해 두었다가 돌려줍니다. 종료할 때는 다른 스레드에서 `mpv_terminate_destroy`를 부르고 끝날 때까지 UI 메시지 펌프를 돌립니다. 이 플러그인을 고칠 때도 UI 스레드에서 mpv를 기다리는 호출을 넣지 않아야 합니다.

영상 영역은 Win32 자식 창이라 WPF 요소를 그 위에 겹쳐 그릴 수 없고, 마우스 입력도 mpv 창이 받습니다. 클릭·더블클릭·휠은 mpv `keybind`로 `script-message`를 보내게 해서 `Clicked`, `DoubleClicked`, `Wheel` 이벤트로 앱에 넘깁니다. 같은 이유로 재생 중인 영상 위에는 파일을 끌어다 놓을 수 없고, 아래 조작 막대에 놓아야 합니다.

`MpvEncoder`는 이 규칙과 상관이 없습니다. 창 없이 libmpv의 인코딩 모드(`o` 옵션)로 돌고, 변환할 때마다 mpv 인스턴스를 새로 만들어 백그라운드 스레드에서 끝날 때까지 기다립니다. 필터 그래프처럼 쉼표와 대괄호가 섞인 옵션 값은 mpv의 `%길이%값` 인용으로 넘깁니다.

### 문서 플러그인의 구조

문서 플러그인 하나에 형식별 문서 엔진(`HwpRenderer`, `WordRenderer`, `MarkdownRenderer`, `TextRenderer`)이 들어 있고, 엔진마다 자기 형식을 읽어 같은 모델(`Model.cs`)로 모은 뒤 `LaidOutDocument`에 넘깁니다. 모델의 길이는 모두 1/96인치이고, 문단의 왼쪽 여백은 한글처럼 첫 줄이 시작하는 자리입니다. 그래서 둘째 줄부터의 자리를 왼쪽 여백으로 보는 Word의 내어쓰기는 `DocxReader`가 내어쓰기만큼 당겨서 옮깁니다.

HWP 5.0은 OLE 복합 파일(CFB) 안에 `FileHeader`, `DocInfo`, `BodyText/SectionN`, `BinData/BINxxxx` 스트림이 있고, 스트림은 raw deflate로 압축된 태그 레코드(태그 10비트, 깊이 10비트, 크기 12비트) 열입니다. `CompoundFile`이 CFB를 직접 읽고, `HwpReader`가 `DocInfo`에서 글꼴·글자 모양·문단 모양·테두리/배경·번호/글머리표·그림 목록을 모은 뒤 구역마다 문단 레코드를 따라가며 표(`tbl `), 그리기 개체(`gso `), 구역 정의(`secd`), 단 정의(`cold`), 머리말·꼬리말(`head`, `foot`), 쪽 번호 위치(`pgnp`), 자동 번호(`atno`), 각주·미주(`fn  `, `en  `) 컨트롤을 읽고 나머지는 건너뜁니다. 문단 글자 속 확장 컨트롤 문자는 같은 문단의 `CTRL_HEADER`와 나온 순서대로 짝을 짓습니다. HWPX는 zip 안의 `Contents/header.xml`, `Contents/section*.xml`, `content.hpf`를 `HwpxReader`가 요소의 로컬 이름으로 읽습니다. 두 형식 모두 같은 모델로 모이고, `FlowBuilder`가 이것을 구역마다 WPF `FlowDocument`로 옮겨 쪽을 나눕니다.

Word 문서는 zip 안의 `word/document.xml`을 `DocxReader`가 읽고, 스타일(`styles.xml`, 바탕 스타일 상속과 문서 기본값), 테마 글꼴(`theme1.xml`), 번호 정의(`numbering.xml`), 각주·미주, 머리말·꼬리말을 관계 파일(`_rels/*.rels`)로 찾아 따라갑니다. 문단 속 구역 설정(`sectPr`)은 그 문단까지를 한 구역으로 끝내고, 복합 필드 중 `PAGE`는 결과 글자 대신 쪽 번호로 바꿉니다. 마크다운은 `MarkdownReader`가 [Markdig](https://github.com/xoofx/markdig)의 구문 트리를 따라가며 모델로 옮깁니다.

문단 번호는 문서를 읽는 순서대로 번호 정의마다 수준별로 세고(`Numberer`), 머리말·꼬리말은 구역에 모아 두었다가 쪽을 그릴 때 그 쪽 번호를 넣어 머리말·꼬리말 영역에 따로 배치해 겹쳐 그립니다. 쪽 번호는 구역을 넘어 1부터 이어서 셉니다.

`FlowDocument`는 만든 스레드에서만 다룰 수 있어서, 문서를 열 때마다 전용 STA 스레드와 `Dispatcher`를 띄우고 배치와 쪽 그리기를 모두 그 스레드에서 합니다. 그래서 앱은 다른 문서 엔진처럼 백그라운드 스레드에서 `RenderPage`를 불러도 되고, 문서를 닫으면 그 스레드도 끝납니다.

### 표 편집의 구조

표 파일을 읽고 쓰는 것은 `ITableFormat` 플러그인이 하고, 화면과 편집은 앱이 합니다. `TableEditor`가 행 목록을 들고 있고, 칸 쓰기·행 추가/삭제·열 추가/삭제는 모두 이 클래스를 거쳐 실행 취소 기록을 남깁니다. 붙여넣기·지우기처럼 여러 칸을 바꾸는 일은 `Batch`로 묶어 한 번에 되돌립니다. 저장 여부는 저장할 때의 실행 취소 기록 맨 위를 기억해 두고 비교해서 정하므로, 고친 뒤 실행 취소로 되돌리면 다시 "저장할 것 없음"이 됩니다.

화면은 `DataGrid`이고 열은 `[0]`, `[1]`처럼 행의 인덱서에 바인딩합니다. `DataGrid`는 한쪽 방향 바인딩이나 setter 없는 속성의 열을 읽기 전용으로 만들기 때문에 바인딩은 양방향(`UpdateSourceTrigger.Explicit`)으로 두고 인덱서에 setter를 두지만, 그 setter는 아무것도 하지 않습니다. 실제 값은 `CellEditEnding`에서 `TableEditor.SetCell`로 넣습니다. 바인딩을 한쪽 방향으로 바꾸거나 setter에서 값을 직접 쓰면 칸을 고칠 수 없게 되거나 실행 취소 기록이 빠집니다.

창의 키 처리(`PreviewKeyDown`)는 표를 볼 때 표 전용 키만 가로채고 나머지는 `DataGrid`에 넘깁니다. 칸을 편집하는 중이면 Ctrl+Z·Ctrl+V·Delete도 편집 상자에 맡깁니다.

## 플러그인 만들기

1. `plugins/MediaPlayer.Plugin.<이름>/`에 클래스 라이브러리를 만들고 `EnableDynamicLoading`을 켭니다. WPF 형식(그림, 창 요소)을 쓰는 플러그인은 `UseWPF`도 켭니다.
2. `MediaPlayer.Core`를 참조하되 `<Private>false</Private>`와 `<ExcludeAssets>runtime</ExcludeAssets>`를 붙여 Core가 플러그인 폴더에 복사되지 않게 합니다.
3. 아래 인터페이스 중 하나를 구현한 공개 클래스를 매개변수 없는 생성자로 만듭니다. 한 플러그인에 여러 클래스를 둬도 됩니다.
   - `IVideoBackend`: 재생 엔진. 이벤트는 어느 스레드에서 올려도 되고, 앱이 UI 스레드로 넘겨서 처리합니다.
   - `IImageDecoder`: 사진 디코더. `Decode`는 백그라운드 스레드에서 불리므로 `Freeze()`한 이미지를 돌려줘야 합니다. 움직이는 사진도 열려면 `IAnimatedImageDecoder`를 구현해 앞 장면과 합성을 마친 장면 목록을 돌려줍니다.
   - `IDocumentRenderer`: 여러 쪽짜리 문서 엔진. 여는 것도, 쪽을 그리는 것도 백그라운드 스레드에서 겹쳐 불릴 수 있습니다.
   - `ITableFormat`: 표 파일 형식. `Read`가 돌려준 `TableFile.Format`(인코딩·구분자 같은 형식 정보)을 앱이 그대로 `Write`에 넘기므로, 형식은 원래 모양대로 저장하는 데 필요한 것을 여기에 담아 둡니다.
   - `IVideoEncoder`: 동영상·GIF 변환기. `Extensions`는 읽을 수 있는 원본 확장자이고, 앱의 저장 메뉴가 이 목록으로 변환 항목을 보여 줍니다.
4. `dotnet build`를 하면 앱의 `plugins` 폴더에 함께 들어갑니다. 이미 빌드된 앱에 붙일 때는 출력 폴더를 통째로 `plugins\<어셈블리 이름>\`에 넣으면 됩니다.

## 라이선스

[GPL-3.0](LICENSE). 함께 배포되는 libmpv(shinchiro 빌드)는 GPL 구성 요소를 포함하고, 마크다운 해석에 쓰는 Markdig는 BSD-2-Clause 라이선스입니다.
