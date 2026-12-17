using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;

namespace RoboaEditor.Tests;

// 막대(소리·재생 위치·도장)를 눌렀을 때 그 자리로 옮기고 손잡이 끌기로 이어지는지. 보이지 않는 창에 막대를 얹는다.
public static class SliderTests
{
    public static void 막대를_누르면_그_자리로_옮기고_놓을_때까지_끌기가_이어진다() => UiThread.Run(() =>
    {
        var slider = new Slider { Width = 200, Minimum = 0, Maximum = 100, Value = 50, Style = (Style)Application.Current.FindResource("FluentSlider") };
        using var source = new HwndSource(new HwndSourceParameters("slider-test") { Width = 300, Height = 100, WindowStyle = 0 }) { RootVisual = slider };
        slider.Measure(new Size(200, 24));
        slider.Arrange(new Rect(0, 0, 200, 24));
        var track = (Track)slider.Template.FindName("PART_Track", slider);
        var changed = 0;
        slider.ValueChanged += (_, _) => changed++;

        slider.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent });

        Check.True(changed > 0, "누른 자리로 옮기지 않았어요");
        Check.True(track.Thumb.IsDragging, "누른 뒤 끌기로 이어지지 않았어요");
        track.Thumb.CancelDrag();
    });
}
