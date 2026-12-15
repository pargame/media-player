using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace MediaPlayer.App;

// 설정 메뉴와, 사용자가 시켜서 하는 업데이트.
public partial class MainWindow
{
    private const string CheckGlyph = "";

    private bool _checkingUpdate;
    private bool _closingForUpdate;

    private void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        var settings = Settings.Current;
        var menu = new ContextMenu { PlacementTarget = SettingsButton, Placement = PlacementMode.Top };

        var auto = Item(SettingsHeader("켤 때 자동으로 업데이트", settings.AutoUpdate), () =>
        {
            settings.AutoUpdate = !settings.AutoUpdate;
            var saved = settings.Save();
            ShowStatus(!saved ? "설정을 저장하지 못했어요. 이번에 켜 둔 동안에만 적용돼요"
                : settings.AutoUpdate ? "켤 때마다 새 버전을 확인해서 업데이트해요"
                : "자동 업데이트를 껐어요. 설정의 [지금 업데이트 확인]으로 업데이트할 수 있어요");
        });
        var check = Item(SettingsHeader("지금 업데이트 확인", false), CheckForUpdate);
        // zip을 풀어 그 자리에서 쓰는 앱과 개발 빌드는 업데이트하지 않으므로 고를 것이 없다.
        auto.IsEnabled = Updater.IsSupported;
        check.IsEnabled = Updater.IsSupported && !_checkingUpdate;

        menu.Items.Add(auto);
        menu.Items.Add(check);
        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Header = SettingsHeader($"{AppTitle} {AppInfo.Version}", false), IsEnabled = false });
        menu.IsOpen = true;
    }

    /// <summary>앞에 체크 표시 자리를 둔 메뉴 글자. 표시가 없는 항목도 같은 자리를 비워 글자 줄을 맞춘다.</summary>
    private UIElement SettingsHeader(string text, bool isChecked) => new StackPanel
    {
        Orientation = Orientation.Horizontal,
        Children =
        {
            new TextBlock
            {
                Text = isChecked ? CheckGlyph : "",
                FontFamily = (FontFamily)FindResource("IconFont"),
                Width = 24,
                VerticalAlignment = VerticalAlignment.Center,
            },
            new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center },
        },
    };

    private async void CheckForUpdate()
    {
        if (_checkingUpdate) return;
        _checkingUpdate = true;
        try
        {
            ShowStatus("새 버전이 있는지 확인하는 중이에요…");
            var (result, release) = await Updater.CheckAsync();
            if (release is null)
            {
                ShowStatus(result switch
                {
                    Updater.Check.UpToDate => $"최신 버전을 쓰고 있어요 ({AppInfo.Version})",
                    Updater.Check.OtherWindowOpen => "로보아뷰어 창이 또 열려 있어요. 다른 창을 닫고 다시 해 주세요",
                    Updater.Check.Unsupported => "설치하지 않고 폴더에서 바로 쓰는 앱은 업데이트하지 않아요",
                    _ => "새 버전을 확인하지 못했어요. 인터넷 연결을 확인하고 다시 해 주세요",
                });
                return;
            }

            // 업데이트하면 앱이 꺼졌다 켜지므로, 저장하지 않은 내용을 먼저 묻는다. 도장을 저장하기로 했으면 저장이 끝난 뒤 다시 온다.
            if (!ConfirmLeaveTable() || !ConfirmLeaveStamps(CheckForUpdate)) return;
            // 받는 동안 고친 내용은 묻지 않고 닫히므로 창을 잠가 둔다.
            IsEnabled = false;
            if (await Updater.InstallAsync(release, _kind == MediaKind.None ? null : _currentPath))
            {
                _closingForUpdate = true;
                Application.Current.Shutdown();
                return;
            }
            IsEnabled = true;
            ShowStatus("업데이트하지 못했어요. 잠시 뒤 다시 해 주세요");
        }
        finally
        {
            _checkingUpdate = false;
        }
    }
}
