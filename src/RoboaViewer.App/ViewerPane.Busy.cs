using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace RoboaViewer.App;

// 오래 걸리는 일을 하는 동안과 파일을 끌어 올리는 동안 화면에 띄우는 안내.
public partial class ViewerPane
{
    // 금방 끝나는 일에 안내가 번쩍이지 않도록 이만큼 지난 뒤에 띄운다.
    private static readonly TimeSpan OpenBusyDelay = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan BackgroundBusyDelay = TimeSpan.FromMilliseconds(500);
    // 끌어 올리는 동안에는 DragOver가 계속 오므로, 이만큼 끊기면 창 밖으로 나간 것으로 본다.
    private static readonly TimeSpan DropHintTimeout = TimeSpan.FromMilliseconds(350);

    private sealed class BusyWork(ViewerPane owner, string text, bool covers, long showAt) : IDisposable
    {
        public string Text { get; } = text;
        public bool Covers { get; } = covers;
        public long ShowAt { get; } = showAt;

        public void Dispose() => owner.EndBusy(this);
    }

    private readonly List<BusyWork> _busy = [];
    private DispatcherTimer? _busyTimer;
    private string? _busyText;
    private DispatcherTimer? _dropTimer;
    private long _lastDragOver;

    /// <summary>
    /// 오래 걸릴 수 있는 일을 시작할 때 부르고, 끝나면 돌려받은 것을 Dispose한다. 그동안 도는 표시와 글자를 띄우고 상태 줄에도 같은 글자를 둔다.
    /// covers면 화면을 어둡게 덮고 가운데에, 아니면 하던 일을 가리지 않게 오른쪽 아래에 띄운다. 조작은 막지 않는다.
    /// </summary>
    private IDisposable Busy(string text, bool covers = false)
    {
        var delay = covers ? OpenBusyDelay : BackgroundBusyDelay;
        var work = new BusyWork(this, text, covers, Environment.TickCount64 + (long)delay.TotalMilliseconds);
        _busy.Add(work);
        UpdateBusy();
        return work;
    }

    private void EndBusy(BusyWork work)
    {
        if (_busy.Remove(work)) UpdateBusy();
    }

    private void UpdateBusy()
    {
        var now = Environment.TickCount64;
        var shown = _busy.LastOrDefault(w => w.ShowAt <= now && w.Covers) ?? _busy.LastOrDefault(w => w.ShowAt <= now);

        _busyTimer?.Stop();
        if (_busy.Where(w => w.ShowAt > now).Select(w => (long?)w.ShowAt).Min() is { } next)
        {
            _busyTimer ??= new DispatcherTimer(DispatcherPriority.Normal, Dispatcher);
            _busyTimer.Tick -= OnBusyTimerTick;
            _busyTimer.Tick += OnBusyTimerTick;
            _busyTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, next - now));
            _busyTimer.Start();
        }

        var wasShown = _busyText is not null;
        _busyText = shown?.Text;
        if (!_statusTimer.IsEnabled) StatusText.Text = _busyText ?? _defaultStatus;
        if (shown is null)
        {
            BusyLayer.Visibility = Visibility.Collapsed;
            BusyRotation.BeginAnimation(RotateTransform.AngleProperty, null);
            return;
        }

        BusyText.Text = shown.Text;
        BusyScrim.Visibility = shown.Covers ? Visibility.Visible : Visibility.Collapsed;
        BusyPill.HorizontalAlignment = shown.Covers ? HorizontalAlignment.Center : HorizontalAlignment.Right;
        BusyPill.VerticalAlignment = shown.Covers ? VerticalAlignment.Center : VerticalAlignment.Bottom;
        if (wasShown) return;
        BusyLayer.Visibility = Visibility.Visible;
        BusyLayer.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)));
        BusyRotation.BeginAnimation(RotateTransform.AngleProperty,
            new DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.9)) { RepeatBehavior = RepeatBehavior.Forever });
    }

    private void OnBusyTimerTick(object? sender, EventArgs e) => UpdateBusy();

    private static string OpeningText(string path) => $"{Path.GetFileName(path)} 여는 중이에요";

    /// <summary>파일을 창 위로 끌어 올린 동안, 놓으면 어떻게 되는지 화면에 보여 준다.</summary>
    private void ShowDropHint(string[] files)
    {
        DropText.Text = StampImagesIn(files).Count > 0 ? "놓으면 도장으로 넣어요" : "놓으면 열어요";
        DropName.Text = files.Length == 1 ? Path.GetFileName(files[0]) : $"{Path.GetFileName(files[0])} 외 {files.Length - 1}개";
        DropLayer.Visibility = Visibility.Visible;
        _lastDragOver = Environment.TickCount64;
        if (_dropTimer is null)
        {
            _dropTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            _dropTimer.Tick += (_, _) =>
            {
                if (Environment.TickCount64 - _lastDragOver > DropHintTimeout.TotalMilliseconds) HideDropHint();
            };
        }
        _dropTimer.Start();
    }

    private void HideDropHint()
    {
        _dropTimer?.Stop();
        DropLayer.Visibility = Visibility.Collapsed;
    }
}
