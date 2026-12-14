using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MediaPlayer.Core;
using Microsoft.Win32;

namespace MediaPlayer.App;

public partial class MainWindow : Window
{
    private enum MediaKind { None, Video, Image }

    private static readonly string AppTitle = FileAssociations.DisplayName;
    private const string PlayGlyph = "";
    private const string PauseGlyph = "";
    private const string MuteGlyph = "";
    private static readonly string[] VolumeGlyphs = ["", "", "", ""];
    private const string FullscreenGlyph = "";
    private const string ExitFullscreenGlyph = "";
    private static readonly double[] SpeedPresets = [0.5, 0.75, 1.0, 1.25, 1.5, 2.0];

    private readonly PluginHost _plugins;
    private readonly DispatcherTimer _uiTimer;
    private readonly DispatcherTimer _statusTimer;
    private IVideoBackend? _video;
    private MediaKind _kind = MediaKind.None;
    private string? _currentPath;
    private string _defaultStatus = "";
    private int _openVersion;
    private bool _seekDragging;
    private bool _updatingSeek;
    private double _speed = 1.0;
    private bool _muted;
    private bool _fullscreen;
    private WindowState _restoreState;

    public MainWindow(PluginHost plugins, string? initialPath)
    {
        InitializeComponent();
        _plugins = plugins;

        foreach (var backend in plugins.VideoBackends)
        {
            backend.Volume = VolumeBar.Value;
            backend.Failed += (_, message) => Dispatcher.BeginInvoke(() => ShowStatus(message));
            backend.Clicked += (_, _) => Dispatcher.BeginInvoke(TakeKeyboardFocus);
            backend.DoubleClicked += (_, _) => Dispatcher.BeginInvoke(ToggleFullscreen);
            backend.Wheel += (_, delta) => Dispatcher.BeginInvoke(() => ChangeVolume(delta * 5));
        }

        _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _uiTimer.Tick += (_, _) => RefreshVideoUi();
        _uiTimer.Start();

        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        _statusTimer.Tick += (_, _) =>
        {
            _statusTimer.Stop();
            StatusText.Text = _defaultStatus;
        };

        SeekBar.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => _seekDragging = true));
        SeekBar.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) =>
        {
            _seekDragging = false;
            _video?.Seek(SeekBar.Value, relative: false);
        }));
        SeekBar.ValueChanged += (_, e) =>
        {
            if (_seekDragging) PositionText.Text = FormatTime(e.NewValue);
            else if (!_updatingSeek) _video?.Seek(e.NewValue, relative: false);
        };
        VolumeBar.ValueChanged += (_, e) =>
        {
            foreach (var backend in _plugins.VideoBackends) backend.Volume = e.NewValue;
            UpdateVolumeGlyph();
        };
        UpdateVolumeGlyph();

        PluginInfo.Text = DescribePlugins();
        SetKind(MediaKind.None);

        if (initialPath is not null) Loaded += (_, _) => OpenFile(initialPath);
    }

    private string DescribePlugins()
    {
        var lines = new List<string>();
        lines.Add(_plugins.Plugins.Count == 0
            ? "불러온 플러그인이 없어요"
            : "플러그인: " + string.Join(", ", _plugins.Plugins.Select(p => p.Name)));
        lines.AddRange(_plugins.Failures.Select(f => "불러오지 못함 — " + f));
        return string.Join("\n", lines);
    }

    private void OpenFile(string path)
    {
        if (!File.Exists(path))
        {
            ShowStatus("파일을 찾을 수 없어요");
            return;
        }
        var extension = Path.GetExtension(path);
        if (_plugins.FindVideo(extension) is { } video)
            OpenVideo(video, path);
        else if (_plugins.FindImage(extension) is { } image)
            _ = OpenImageAsync(image, path);
        else
            ShowStatus($"{extension} 파일을 열 수 있는 플러그인이 없어요");
    }

    private void OpenVideo(IVideoBackend backend, string path)
    {
        _openVersion++;
        if (_video is not null && _video != backend) _video.Stop();
        _video = backend;
        if (VideoSlot.Content != backend.View) VideoSlot.Content = backend.View;
        backend.Speed = _speed;
        backend.IsMuted = _muted;

        ImageView.Source = null;
        _currentPath = path;
        SetKind(MediaKind.Video);
        backend.Open(path);
        SetDefaultStatus(DescribeFile(path));
    }

    private static string DescribeFile(string path, string? extra = null)
    {
        var parts = new List<string> { Path.GetExtension(path).TrimStart('.').ToUpperInvariant() };
        if (extra is not null) parts.Add(extra);
        var bytes = new FileInfo(path).Length;
        parts.Add(bytes >= 1 << 20 ? $"{bytes / (1024.0 * 1024):0.#} MB" : $"{Math.Max(1, bytes / 1024)} KB");
        return string.Join("  ·  ", parts);
    }

    private async Task OpenImageAsync(IImageDecoder decoder, string path)
    {
        var version = ++_openVersion;
        _currentPath = path;
        try
        {
            var image = await Task.Run(() => decoder.Decode(path));
            if (version != _openVersion) return;

            _video?.Stop();
            ImageView.Source = image;
            SetKind(MediaKind.Image);
            var size = image is BitmapSource bitmap ? $"{bitmap.PixelWidth} × {bitmap.PixelHeight}" : null;
            SetDefaultStatus(DescribeFile(path, size));
        }
        catch (Exception ex)
        {
            if (version == _openVersion) ShowStatus($"사진을 열지 못했어요: {ex.Message}");
        }
    }

    private void SetKind(MediaKind kind)
    {
        _kind = kind;
        VideoSlot.Visibility = kind == MediaKind.Video ? Visibility.Visible : Visibility.Collapsed;
        ImageView.Visibility = kind == MediaKind.Image ? Visibility.Visible : Visibility.Collapsed;
        Placeholder.Visibility = kind == MediaKind.None ? Visibility.Visible : Visibility.Collapsed;

        var videoOnly = kind == MediaKind.Video ? Visibility.Visible : Visibility.Collapsed;
        foreach (UIElement element in new UIElement[]
                 {
                     SeekRow, BackButton, PlayButton, StopButton, ForwardButton, SpeedButton, MuteButton, VolumeBar,
                 })
            element.Visibility = videoOnly;

        UpdateNavigationButtons();
        var name = _currentPath is null || kind == MediaKind.None ? null : Path.GetFileName(_currentPath);
        TitleText.Text = name ?? "";
        Title = name is null ? AppTitle : $"{name} - {AppTitle}";
    }

    private void UpdateVolumeGlyph()
    {
        var level = VolumeBar.Value <= 0 ? 0 : VolumeBar.Value < 34 ? 1 : VolumeBar.Value < 67 ? 2 : 3;
        MuteButton.Content = _muted ? MuteGlyph : VolumeGlyphs[level];
    }

    private void RefreshVideoUi()
    {
        if (_kind != MediaKind.Video || _video is null) return;
        var duration = _video.Duration;
        var position = _video.Position;

        _updatingSeek = true;
        SeekBar.Maximum = Math.Max(duration, 1);
        if (!_seekDragging)
        {
            SeekBar.Value = Math.Min(position, SeekBar.Maximum);
            PositionText.Text = FormatTime(position);
        }
        _updatingSeek = false;

        DurationText.Text = FormatTime(duration);
        PlayButton.Content = _video.IsPaused ? PlayGlyph : PauseGlyph;
    }

    private static string FormatTime(double seconds)
    {
        var time = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss") : time.ToString(@"m\:ss");
    }

    private void TogglePlay()
    {
        if (_kind != MediaKind.Video || _video is null) return;
        _video.IsPaused = !_video.IsPaused;
        RefreshVideoUi();
    }

    private void StopToStart()
    {
        if (_kind != MediaKind.Video || _video is null) return;
        _video.IsPaused = true;
        _video.Seek(0, relative: false);
        RefreshVideoUi();
    }

    private void SeekBy(double seconds)
    {
        if (_kind != MediaKind.Video || _video is null) return;
        _video.Seek(seconds, relative: true);
        ShowStatus(seconds > 0 ? $"{seconds}초 앞으로" : $"{-seconds}초 뒤로");
    }

    private void ChangeVolume(double delta)
    {
        if (_kind != MediaKind.Video) return;
        VolumeBar.Value = Math.Clamp(VolumeBar.Value + delta, 0, 100);
        ShowStatus($"볼륨 {VolumeBar.Value:0}%");
    }

    private void ToggleMute()
    {
        if (_kind != MediaKind.Video) return;
        _muted = !_muted;
        foreach (var backend in _plugins.VideoBackends) backend.IsMuted = _muted;
        UpdateVolumeGlyph();
        ShowStatus(_muted ? "음소거" : "음소거 해제");
    }

    private void SetSpeed(double speed)
    {
        if (_kind != MediaKind.Video) return;
        _speed = Math.Round(Math.Clamp(speed, 0.25, 4.0), 2);
        foreach (var backend in _plugins.VideoBackends) backend.Speed = _speed;
        SpeedButton.Content = $"{_speed:0.##}×";
        ShowStatus($"재생 속도 {_speed:0.##}배");
    }

    private void CycleSpeed()
    {
        var next = SpeedPresets.FirstOrDefault(s => s > _speed + 0.001);
        SetSpeed(next == 0 ? SpeedPresets[0] : next);
    }

    /// <summary>같은 폴더에서 지금 보고 있는 것과 같은 종류(동영상/사진)의 파일을 탐색기 순서로 모으고, 지금 파일의 위치를 함께 돌려준다.</summary>
    private (List<string> Files, int Index) GetSiblings()
    {
        if (_kind == MediaKind.None || _currentPath is null || Path.GetDirectoryName(_currentPath) is not { } folder)
            return ([], -1);
        var isVideo = _plugins.FindVideo(Path.GetExtension(_currentPath)) is not null;
        var files = Directory.EnumerateFiles(folder)
            .Where(f => isVideo
                ? _plugins.FindVideo(Path.GetExtension(f)) is not null
                : _plugins.FindImage(Path.GetExtension(f)) is not null)
            .Order(NaturalFileNameComparer.Instance)
            .ToList();
        return (files, files.FindIndex(f => string.Equals(f, _currentPath, StringComparison.OrdinalIgnoreCase)));
    }

    private void UpdateNavigationButtons()
    {
        var (files, index) = GetSiblings();
        PrevFileButton.IsEnabled = index > 0;
        NextFileButton.IsEnabled = index >= 0 && index < files.Count - 1;
    }

    private void Navigate(int direction)
    {
        var (files, index) = GetSiblings();
        var target = index + direction;
        if (index < 0 || target < 0 || target >= files.Count)
        {
            UpdateNavigationButtons();
            return;
        }
        OpenFile(files[target]);
    }

    private void ToggleFullscreen()
    {
        if (!_fullscreen)
        {
            _restoreState = WindowState;
            WindowStyle = WindowStyle.None;
            WindowState = WindowState.Normal;
            WindowState = WindowState.Maximized;
            ControlBar.Visibility = Visibility.Collapsed;
            FullscreenButton.Content = ExitFullscreenGlyph;
        }
        else
        {
            WindowStyle = WindowStyle.SingleBorderWindow;
            WindowState = _restoreState;
            ControlBar.Visibility = Visibility.Visible;
            FullscreenButton.Content = FullscreenGlyph;
        }
        _fullscreen = !_fullscreen;
        TakeKeyboardFocus();
    }

    // 영상 위를 클릭하면 키보드 포커스가 mpv 창으로 넘어가므로 다시 가져온다.
    private void TakeKeyboardFocus()
    {
        Activate();
        NativeMethods.SetFocus(new WindowInteropHelper(this).Handle);
        Keyboard.Focus(this);
    }

    private void SetDefaultStatus(string text)
    {
        _defaultStatus = text;
        if (!_statusTimer.IsEnabled) StatusText.Text = text;
    }

    private void ShowStatus(string message)
    {
        StatusText.Text = message;
        _statusTimer.Stop();
        _statusTimer.Start();
    }

    private void ShowOpenDialog()
    {
        var video = _plugins.VideoBackends.SelectMany(p => p.Extensions).Distinct().ToList();
        var image = _plugins.ImageDecoders.SelectMany(p => p.Extensions).Distinct().ToList();
        static string Pattern(IEnumerable<string> extensions) => string.Join(";", extensions.Select(e => "*" + e));

        var filters = new List<string> { $"지원하는 모든 파일|{Pattern(video.Concat(image))}" };
        if (video.Count > 0) filters.Add($"동영상·음악|{Pattern(video)}");
        if (image.Count > 0) filters.Add($"사진|{Pattern(image)}");
        filters.Add("모든 파일|*.*");

        var dialog = new OpenFileDialog { Filter = string.Join("|", filters) };
        if (_currentPath is not null) dialog.InitialDirectory = Path.GetDirectoryName(_currentPath);
        if (dialog.ShowDialog(this) == true) OpenFile(dialog.FileName);
    }

    // 제목 표시줄을 어두운 조작바와 같은 색으로 맞춘다(Windows 11 22000 이상, 그 아래에서는 무시된다).
    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var bar = ((System.Windows.Media.SolidColorBrush)FindResource("BarBrush")).Color;
        NativeMethods.SetDwmInt(hwnd, NativeMethods.DwmUseImmersiveDarkMode, 1);
        NativeMethods.SetDwmInt(hwnd, NativeMethods.DwmCaptionColor, bar.R | bar.G << 8 | bar.B << 16);
        NativeMethods.SetDwmInt(hwnd, NativeMethods.DwmTextColor, 0xFFFFFF);
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        var video = _kind == MediaKind.Video;
        switch (e.Key)
        {
            case Key.O when Keyboard.Modifiers.HasFlag(ModifierKeys.Control): ShowOpenDialog(); break;
            case Key.Space: TogglePlay(); break;
            case Key.Left: if (video) SeekBy(-5); else Navigate(-1); break;
            case Key.Right: if (video) SeekBy(5); else Navigate(1); break;
            case Key.Up: ChangeVolume(5); break;
            case Key.Down: ChangeVolume(-5); break;
            case Key.PageUp: Navigate(-1); break;
            case Key.PageDown: Navigate(1); break;
            case Key.F or Key.F11 or Key.Enter: ToggleFullscreen(); break;
            case Key.Escape when _fullscreen: ToggleFullscreen(); break;
            case Key.M: ToggleMute(); break;
            case Key.OemOpenBrackets: SetSpeed(_speed - 0.25); break;
            case Key.OemCloseBrackets: SetSpeed(_speed + 0.25); break;
            case Key.Back: SetSpeed(1.0); break;
            default: return;
        }
        e.Handled = true;
    }

    private void OnStageMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) ToggleFullscreen();
    }

    private void OnStageWheel(object sender, MouseWheelEventArgs e)
    {
        if (_kind == MediaKind.Image) Navigate(e.Delta > 0 ? -1 : 1);
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files) OpenFile(files[0]);
    }

    private void OnOpenClick(object sender, RoutedEventArgs e) => ShowOpenDialog();
    private void OnPrevFileClick(object sender, RoutedEventArgs e) => Navigate(-1);
    private void OnNextFileClick(object sender, RoutedEventArgs e) => Navigate(1);
    private void OnBackClick(object sender, RoutedEventArgs e) => SeekBy(-10);
    private void OnForwardClick(object sender, RoutedEventArgs e) => SeekBy(10);
    private void OnPlayClick(object sender, RoutedEventArgs e) => TogglePlay();
    private void OnStopClick(object sender, RoutedEventArgs e) => StopToStart();
    private void OnSpeedClick(object sender, RoutedEventArgs e) => CycleSpeed();
    private void OnMuteClick(object sender, RoutedEventArgs e) => ToggleMute();
    private void OnFullscreenClick(object sender, RoutedEventArgs e) => ToggleFullscreen();

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        _uiTimer.Stop();
        _statusTimer.Stop();
        _plugins.Dispose();
    }
}
