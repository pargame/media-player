using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace RoboaEditor.App;

/// <summary>
/// 메뉴 항목이나 꺼내 둔 단추를 잡아 옮기는 동안의 일. 글씨 상자가 커서를 따라다니고, 놓으면 들어갈 자리로 미끄러져 들어간다.
/// Windows의 끌어 놓기(DoDragDrop)는 커서 모양만 바꾸고 끌리는 것을 보여 주지 않아서, 마우스를 붙잡고 직접 움직인다.
/// </summary>
internal sealed class MenuPinDrag
{
    // 상자 둘레에 그림자가 잘리지 않게 두는 자리.
    private const double Shadow = 14;

    private readonly ViewerPane _pane;
    private readonly FrameworkElement _source;
    private readonly string _name;
    private readonly bool _pinned;
    private readonly Action? _finished;
    private readonly Window _ghost;
    private readonly FrameworkElement _chip;
    private readonly NativeMethods.ScreenPoint _origin;
    private readonly Vector _grab;
    private readonly double _sourceOpacity;
    private bool _ended;

    public static bool Active { get; private set; }

    /// <param name="pinned">이미 꺼내 둔 단추를 잡았으면 true. 막대 밖에 놓으면 메뉴로 돌려놓는다.</param>
    /// <param name="finished">놓거나 그만두어 다 끝난 뒤에 할 일(메뉴 닫기 등).</param>
    public static void Start(ViewerPane pane, FrameworkElement source, string name, bool pinned, Action? finished = null)
    {
        if (!Active) new MenuPinDrag(pane, source, name, pinned, finished).Begin();
    }

    private MenuPinDrag(ViewerPane pane, FrameworkElement source, string name, bool pinned, Action? finished)
    {
        (_pane, _source, _name, _pinned, _finished) = (pane, source, name, pinned, finished);
        _chip = new ToggleButton
        {
            Style = (Style)pane.FindResource("ChipToggle"),
            Content = name,
            IsChecked = (source as ToggleButton)?.IsChecked ?? false,
            Margin = new Thickness(Shadow),
            // 창은 Windows가 정한 최소 너비보다 좁아지지 않으므로, 짧은 이름의 상자가 거기에 맞춰 늘어나지 않게 한다.
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 14, ShadowDepth = 3, Opacity = 0.45 },
        };
        _ghost = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.WidthAndHeight,
            WindowStartupLocation = WindowStartupLocation.Manual,
            ShowActivated = false,
            ShowInTaskbar = false,
            Topmost = true,
            IsHitTestVisible = false,
            Content = _chip,
        };
        _chip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var width = _chip.DesiredSize.Width - 2 * Shadow;
        var height = _chip.DesiredSize.Height - 2 * Shadow;
        // 잡은 자리가 상자 안에서도 같은 자리가 되게 한다. 메뉴 줄은 상자보다 넓으므로 상자 안으로 끌어들인다.
        var at = Mouse.GetPosition(source);
        _grab = new Vector(Shadow + Math.Clamp(at.X, 10, Math.Max(10, width - 10)), Shadow + Math.Clamp(at.Y, 6, height - 6));
        _origin = NativeMethods.CursorPosition();
        _sourceOpacity = source.Opacity;
        ChipWidth = width;
    }

    public double ChipWidth { get; }

    private void Begin()
    {
        Active = true;
        _ghost.SourceInitialized += (_, _) =>
        {
            NativeMethods.MakeClickThrough(new WindowInteropHelper(_ghost).Handle);
            MoveGhost(_origin);
        };
        _ghost.Show();
        _source.Opacity = 0.3;
        _source.PreviewMouseMove += OnMove;
        _source.PreviewMouseLeftButtonUp += OnUp;
        _source.LostMouseCapture += OnLost;
        Mouse.OverrideCursor = Cursors.SizeAll;
        if (!_source.CaptureMouse())
        {
            End();
            return;
        }
        _pane.ShowPinSlot(_name, ChipWidth, null);
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        e.Handled = true;
        if (Keyboard.IsKeyDown(Key.Escape))
        {
            _source.ReleaseMouseCapture();
            return;
        }
        var cursor = NativeMethods.CursorPosition();
        MoveGhost(cursor);
        _pane.ShowPinSlot(_name, ChipWidth, cursor);
    }

    private async void OnUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (_ended) return;
        _ended = true;
        Release();
        var cursor = NativeMethods.CursorPosition();
        var drop = _pane.ShowPinSlot(_name, ChipWidth, cursor);
        if (drop is { } target)
        {
            await GlideAsync(target.Place);
            ViewerPane.MenuPins.Pin(_name, target.After);
        }
        else if (_pinned) ViewerPane.MenuPins.Unpin(_name);
        else await GlideAsync(Corner(_origin));
        End();
    }

    // Esc를 누르거나 메뉴가 닫히는 등으로 마우스를 놓쳤으면 그만둔다.
    private void OnLost(object sender, MouseEventArgs e)
    {
        if (_ended) return;
        _ended = true;
        Release();
        End();
    }

    private void Release()
    {
        _source.PreviewMouseMove -= OnMove;
        _source.PreviewMouseLeftButtonUp -= OnUp;
        _source.LostMouseCapture -= OnLost;
        Mouse.OverrideCursor = null;
        _source.ReleaseMouseCapture();
    }

    private void End()
    {
        Active = false;
        Mouse.OverrideCursor = null;
        _source.Opacity = _sourceOpacity;
        _ghost.Close();
        _pane.HidePinSlot();
        _finished?.Invoke();
        _pane.RefreshPins();
    }

    private double PixelsPerUnit => VisualTreeHelper.GetDpi(_pane).DpiScaleX;

    private NativeMethods.ScreenPoint Corner(NativeMethods.ScreenPoint cursor) =>
        new((int)Math.Round(cursor.X - _grab.X * PixelsPerUnit), (int)Math.Round(cursor.Y - _grab.Y * PixelsPerUnit));

    private void MoveGhost(NativeMethods.ScreenPoint cursor) => PlaceGhost(Corner(cursor));

    private void PlaceGhost(NativeMethods.ScreenPoint corner) =>
        NativeMethods.MoveWindow(new WindowInteropHelper(_ghost).Handle, corner.X, corner.Y);

    /// <summary>상자를 그 자리(상자의 왼쪽 위)로 짧게 미끄러뜨린다.</summary>
    private async Task GlideAsync(NativeMethods.ScreenPoint to)
    {
        if (!NativeMethods.GetWindowRect(new WindowInteropHelper(_ghost).Handle, out var from)) return;
        var done = new TaskCompletionSource();
        var started = Stopwatch.GetTimestamp();
        void Step(object? sender, EventArgs e)
        {
            var progress = Motion.SettleProgress(Stopwatch.GetElapsedTime(started));
            PlaceGhost(new((int)Math.Round(from.Left + (to.X - from.Left) * progress), (int)Math.Round(from.Top + (to.Y - from.Top) * progress)));
            if (progress >= 1) done.TrySetResult();
        }
        CompositionTarget.Rendering += Step;
        await done.Task;
        CompositionTarget.Rendering -= Step;
    }

    /// <summary>화면의 그 자리에 상자가 꼭 겹치게 하려면 상자 창을 둘 왼쪽 위.</summary>
    public static NativeMethods.ScreenPoint GhostCorner(Point chipOnScreen, double pixelsPerUnit) =>
        new((int)Math.Round(chipOnScreen.X - Shadow * pixelsPerUnit), (int)Math.Round(chipOnScreen.Y - Shadow * pixelsPerUnit));
}
