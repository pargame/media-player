using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace RoboaEditor.App;

/// <summary>
/// 막대의 아무 곳이나 누르면 그 자리로 옮기고, 놓기 전까지 끄는 대로 값을 바꾼다.
/// WPF의 IsMoveToPointEnabled는 누른 자리로 옮기기만 하고 끌기는 손잡이를 정확히 잡았을 때만 되므로,
/// 옮긴 뒤 손잡이에 누르기를 넘겨 그대로 끌기가 시작되게 한다.
/// </summary>
public static class SliderDrag
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(SliderDrag), new PropertyMetadata(false, OnIsEnabledChanged));

    public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);

    private static void OnIsEnabledChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is not Slider slider) return;
        slider.PreviewMouseLeftButtonDown -= OnPress;
        if ((bool)e.NewValue) slider.PreviewMouseLeftButtonDown += OnPress;
    }

    private static void OnPress(object sender, MouseButtonEventArgs e)
    {
        var slider = (Slider)sender;
        if (slider.Template.FindName("PART_Track", slider) is not Track { Thumb: { } thumb } track || thumb.IsMouseOver) return;
        slider.Value = track.ValueFromPoint(e.GetPosition(track));
        track.UpdateLayout();
        thumb.RaiseEvent(new MouseButtonEventArgs(e.MouseDevice, e.Timestamp, MouseButton.Left)
        {
            RoutedEvent = UIElement.MouseLeftButtonDownEvent,
            Source = thumb,
        });
        e.Handled = true;
    }
}
