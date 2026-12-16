using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace RoboaEditor.App;

/// <summary>
/// 켤 때 새 버전을 받는 동안 띄우는 작은 창. 받은 비율을 막대와 숫자로 보여 준다.
/// 새 버전이 있는지 확인하는 것이 길어질 때도 막대 없이 같은 모양으로 띄운다.
/// </summary>
internal sealed class UpdateWindow : Window
{
    private readonly TextBlock _detail;
    private readonly Border _fill;
    private readonly Border _track;
    private double _fraction;

    public UpdateWindow(Version version, NativeMethods.ScreenPoint at) : this($"로보아 에디터 {version}로 업데이트하는 중이에요", at) => SetProgress(0);

    /// <summary>새 버전이 있는지 확인하는 동안 띄우는 안내.</summary>
    public static UpdateWindow Checking(NativeMethods.ScreenPoint at)
    {
        var window = new UpdateWindow("로보아 에디터를 여는 중이에요", at);
        window._detail.Text = "새 버전이 있는지 확인하고 있어요";
        window._track.Visibility = Visibility.Collapsed;
        return window;
    }

    private UpdateWindow(string heading, NativeMethods.ScreenPoint at)
    {
        // 앱을 연 모니터의 가운데에 띄운다. 크기는 이때 이미 정해져 있다.
        SourceInitialized += (_, _) => NativeMethods.CenterOnMonitor(new System.Windows.Interop.WindowInteropHelper(this).Handle, at);
        Title = "로보아 에디터 업데이트";
        Width = 400;
        SizeToContent = SizeToContent.Height;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = (FontFamily)FindResource("TextFont");
        Foreground = (Brush)FindResource("TextPrimaryBrush");

        _detail = new TextBlock { FontSize = 12, Margin = new Thickness(0, 6, 0, 0), Foreground = (Brush)FindResource("TextSecondaryBrush") };
        _fill = new Border { CornerRadius = new CornerRadius(3), Background = (Brush)FindResource("AccentGradient"), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        _track = new Border
        {
            Height = 6,
            Margin = new Thickness(0, 16, 0, 0),
            CornerRadius = new CornerRadius(3),
            Background = (Brush)FindResource("ChipBrush"),
            Child = _fill,
        };
        _track.SizeChanged += (_, _) => Layout();
        Content = new Border
        {
            Margin = new Thickness(12),
            Padding = new Thickness(24, 20, 24, 22),
            CornerRadius = new CornerRadius(16),
            Background = (Brush)FindResource("BarBrush"),
            BorderBrush = (Brush)FindResource("DividerBrush"),
            BorderThickness = new Thickness(1),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Opacity = 0.5 },
            Child = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = heading, FontSize = 15, FontWeight = FontWeights.SemiBold },
                    _detail,
                    _track,
                },
            },
        };
    }

    /// <summary>받은 비율(0~1). 전체 크기를 모르면 null이다. 다른 스레드에서 불러도 된다.</summary>
    public void SetProgress(double? fraction) => Dispatcher.BeginInvoke(() =>
    {
        _fraction = fraction ?? 0;
        _detail.Text = fraction is { } f ? $"새 버전을 받는 중 · {f:P0}" : "새 버전을 받는 중";
        Layout();
    });

    public void SetPreparing() => Dispatcher.BeginInvoke(() =>
    {
        _fraction = 1;
        _detail.Text = "설치를 준비하는 중 · 잠시 뒤 다시 열려요";
        Layout();
    });

    private void Layout() => _fill.Width = Math.Max(0, _track.ActualWidth * _fraction);
}
