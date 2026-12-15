using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MediaPlayer.Core;
using Microsoft.Win32;

namespace MediaPlayer.App;

public partial class MainWindow : Window
{
    private enum MediaKind { None, Video, Image, Document, Table }

    private static readonly string AppTitle = FileAssociations.DisplayName;
    // 창 제목 줄에 보이는 이름. 지금 쓰는 버전을 함께 보여 준다.
    private static readonly string WindowTitle = $"{AppTitle} {AppInfo.Version}";
    private const string PlayGlyph = "";
    private const string PauseGlyph = "";
    private const string MuteGlyph = "";
    private static readonly string[] VolumeGlyphs = ["", "", "", ""];
    private const string FullscreenGlyph = "";
    private const string ExitFullscreenGlyph = "";
    private static readonly double[] SpeedPresets = [0.5, 0.75, 1.0, 1.25, 1.5, 2.0];
    private const double DocumentMargin = 16;
    // PDF 쪽을 사진으로 저장할 때의 배율(1/96인치 기준이라 2배면 192dpi).
    private const double PageExportScale = 2;
    private const int PageExportMaxPixels = 8000;

    private readonly PluginHost _plugins;
    private readonly DispatcherTimer _uiTimer;
    private readonly DispatcherTimer _statusTimer;
    private readonly DispatcherTimer _animationTimer;
    private readonly DispatcherTimer _resizeTimer;
    private readonly CancellationTokenSource _closing = new();
    private IVideoBackend? _video;
    private MediaKind _kind = MediaKind.None;
    private string? _currentPath;
    // 여는 중이라 아직 화면에 뜨지 않은 파일. 다 열리면 _currentPath가 되고, 못 열면 버린다.
    // 이전·다음 화살표는 이 파일 기준으로 바로 맞추고, 저장 같은 일은 화면에 떠 있는 _currentPath에 한다.
    private string? _pendingPath;
    private string _defaultStatus = "";
    private int _openVersion;
    private bool _seekDragging;
    private bool _updatingSeek;
    private double _speed = 1.0;
    private bool _muted;
    private bool _fullscreen;
    private WindowState _restoreState;
    private IReadOnlyList<AnimationFrame>? _frames;
    private int _frameIndex;
    private IDocument? _document;
    private int _page;
    private int _renderVersion;
    private bool _converting;

    public MainWindow(PluginHost plugins, string? initialPath)
    {
        Themes.EnsureApplied();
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
            StatusText.Text = _busyText ?? _defaultStatus;
        };

        _animationTimer = new DispatcherTimer();
        _animationTimer.Tick += (_, _) => ShowNextFrame();

        // 창 크기를 바꾸는 동안에는 기다렸다가, 멈추면 지금 크기에 맞춰 쪽을 다시 그린다.
        _resizeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _resizeTimer.Tick += (_, _) =>
        {
            _resizeTimer.Stop();
            _ = RenderPageAsync();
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
        // 명령줄로 받은 경로는 상대 경로이거나 /로 적혀 있을 수 있다. 같은 폴더의 파일 목록과 견줄 수 있게 맞춰 둔다.
        path = Path.GetFullPath(path);
        if (!ConfirmLeaveTable() || !ConfirmLeaveStamps(() => OpenFile(path))) return;
        var extension = Path.GetExtension(path);
        if (_plugins.FindVideo(extension) is { } video)
            OpenVideo(video, path);
        else if (_plugins.FindImage(extension) is { } image)
            _ = OpenImageAsync(image, path);
        else if (_plugins.FindDocument(extension) is { } document)
            _ = OpenDocumentAsync(document, path);
        else if (_plugins.FindTable(extension) is { } table)
            _ = OpenTableAsync(table, path);
        else
        {
            ShowStatus($"{extension} 파일을 열 수 있는 플러그인이 없어요");
            OfferUpdateFor(path);
        }
    }

    /// <summary>파일을 열기 시작한다. 이전·다음 화살표를 이 파일 기준으로 바로 맞추고, 이번 열기의 번호를 돌려준다.</summary>
    private int BeginOpen(string path)
    {
        _pendingPath = path;
        UpdateNavigationButtons();
        return ++_openVersion;
    }

    /// <summary>다 열린 파일을 지금 보는 파일로 삼는다. 화면을 바꾸기 직전에 부른다.</summary>
    private void ShowAsCurrent(string path)
    {
        _pendingPath = null;
        _currentPath = path;
    }

    /// <summary>열지 못했다고 알리고, 화살표를 화면에 떠 있는 파일 기준으로 되돌린다.</summary>
    private void FailOpen(string message)
    {
        _pendingPath = null;
        UpdateNavigationButtons();
        ShowStatus(message);
    }

    private void OpenVideo(IVideoBackend backend, string path)
    {
        _openVersion++;
        if (_video is not null && _video != backend) _video.Stop();
        _video = backend;
        if (VideoSlot.Content != backend.View) VideoSlot.Content = backend.View;
        backend.Speed = _speed;
        backend.IsMuted = _muted;

        ClearImageContent();
        _pendingPath = null;
        _currentPath = path;
        SetKind(MediaKind.Video);
        backend.Open(path);
        SetDefaultStatus(DescribeFile(path));
    }

    private static string DescribeFile(string path, params string?[] extras)
    {
        var parts = new List<string> { Path.GetExtension(path).TrimStart('.').ToUpperInvariant() };
        parts.AddRange(extras.OfType<string>());
        var bytes = new FileInfo(path).Length;
        parts.Add(bytes >= 1 << 20 ? $"{bytes / (1024.0 * 1024):0.#} MB" : $"{Math.Max(1, bytes / 1024)} KB");
        return string.Join("  ·  ", parts);
    }

    private async Task OpenImageAsync(IImageDecoder decoder, string path)
    {
        var version = BeginOpen(path);
        using var busy = Busy(OpeningText(path), covers: true);
        try
        {
            var (image, frames) = await Task.Run<(ImageSource, IReadOnlyList<AnimationFrame>?)>(() =>
            {
                var animation = (decoder as IAnimatedImageDecoder)?.DecodeAnimation(path);
                return animation is { Count: > 1 } ? (animation[0].Image, animation) : (decoder.Decode(path), null);
            });
            if (version != _openVersion) return;

            _video?.Stop();
            ClearImageContent();
            ShowAsCurrent(path);
            ImageView.Source = image;
            SetKind(MediaKind.Image);
            if (frames is not null && !StampMode) StartAnimation(frames);
            else if (frames is not null) _frames = frames;
            var size = image is BitmapSource bitmap ? $"{bitmap.PixelWidth} × {bitmap.PixelHeight}" : null;
            SetDefaultStatus(DescribeFile(path, size, frames is null ? null : $"{frames.Count}장면"));
        }
        catch (Exception ex)
        {
            if (version == _openVersion) FailOpen($"사진을 열지 못했어요: {ex.Message}");
        }
    }

    private void StartAnimation(IReadOnlyList<AnimationFrame> frames)
    {
        _frames = frames;
        _frameIndex = 0;
        _animationTimer.Interval = frames[0].Delay;
        _animationTimer.Start();
    }

    private void ShowNextFrame()
    {
        if (_frames is not { } frames) return;
        _frameIndex = (_frameIndex + 1) % frames.Count;
        ImageView.Source = frames[_frameIndex].Image;
        _animationTimer.Interval = frames[_frameIndex].Delay;
    }

    /// <summary>사진·문서 화면을 비운다. 다른 파일을 띄우기 직전에 부른다.</summary>
    private void ClearImageContent()
    {
        _animationTimer.Stop();
        _frames = null;
        _document?.Dispose();
        _document = null;
        _renderVersion++;
        ImageView.Source = null;
        ImageView.Width = ImageView.Height = double.NaN;
        ClearTable();
        ClearStamps();
    }

    private async Task OpenDocumentAsync(IDocumentRenderer renderer, string path)
    {
        var version = BeginOpen(path);
        using var busy = Busy(OpeningText(path), covers: true);
        try
        {
            var document = await Task.Run(() => renderer.Open(path));
            if (version != _openVersion)
            {
                document.Dispose();
                return;
            }

            _video?.Stop();
            ClearImageContent();
            ShowAsCurrent(path);
            _document = document;
            _page = 0;
            SetKind(MediaKind.Document);
            SetDefaultStatus(DescribeFile(path, $"{document.PageCount}쪽"));
            await RenderPageAsync();
        }
        catch (Exception ex)
        {
            if (version == _openVersion) FailOpen($"문서를 열지 못했어요: {ex.Message}");
        }
    }

    /// <summary>지금 쪽을 화면 크기와 DPI에 맞춰 그려서, 확대·축소 없이 또렷하게 보이게 한다.</summary>
    private async Task RenderPageAsync()
    {
        if (_document is not { } document || Stage.ActualWidth < 1 || Stage.ActualHeight < 1) return;
        var page = _page;
        var version = ++_renderVersion;
        UpdatePageUi();
        try
        {
            var size = await Task.Run(() => document.GetPageSize(page));
            var fit = Math.Max(0.05, Math.Min((Stage.ActualWidth - 2 * DocumentMargin) / size.Width,
                (Stage.ActualHeight - 2 * DocumentMargin) / size.Height));
            var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            var image = await Task.Run(() => document.RenderPage(page, fit * dpi));
            if (version != _renderVersion) return;
            ImageView.Width = size.Width * fit;
            ImageView.Height = size.Height * fit;
            ImageView.Source = image;
            // 쪽 크기가 같으면 도장 층의 크기 변경 알림이 오지 않으므로 직접 다시 그린다.
            await Dispatcher.InvokeAsync(RefreshStamps, DispatcherPriority.Loaded);
        }
        catch (Exception ex)
        {
            if (version == _renderVersion) ShowStatus($"쪽을 그리지 못했어요: {ex.Message}");
        }
    }

    private void GoToPage(int page)
    {
        if (_document is null) return;
        page = Math.Clamp(page, 0, _document.PageCount - 1);
        if (page == _page) return;
        _page = page;
        _ = RenderPageAsync();
    }

    private void UpdatePageUi()
    {
        var count = _document?.PageCount ?? 0;
        PageText.Text = count == 0 ? "" : $"{_page + 1} / {count}";
        PrevPageButton.IsEnabled = _page > 0;
        NextPageButton.IsEnabled = _page < count - 1;
    }

    private void SetKind(MediaKind kind)
    {
        _kind = kind;
        VideoSlot.Visibility = kind == MediaKind.Video ? Visibility.Visible : Visibility.Collapsed;
        ImageView.Visibility = kind is MediaKind.Image or MediaKind.Document ? Visibility.Visible : Visibility.Collapsed;
        Placeholder.Visibility = kind == MediaKind.None ? Visibility.Visible : Visibility.Collapsed;
        TableHost.Visibility = kind == MediaKind.Table ? Visibility.Visible : Visibility.Collapsed;

        var videoOnly = kind == MediaKind.Video ? Visibility.Visible : Visibility.Collapsed;
        foreach (UIElement element in new UIElement[]
                 {
                     SeekRow, BackButton, PlayButton, StopButton, ForwardButton, SpeedButton, MuteButton, VolumeBar,
                 })
            element.Visibility = videoOnly;
        var documentOnly = kind == MediaKind.Document ? Visibility.Visible : Visibility.Collapsed;
        foreach (UIElement element in new UIElement[] { PrevPageButton, PageText, NextPageButton })
            element.Visibility = documentOnly;
        StampButton.Visibility = kind is MediaKind.Image or MediaKind.Document ? Visibility.Visible : Visibility.Collapsed;
        if (StampButton.Visibility != Visibility.Visible && StampMode) ShowStampPanel(false);
        var tableOnly = kind == MediaKind.Table ? Visibility.Visible : Visibility.Collapsed;
        foreach (UIElement element in new UIElement[] { UndoButton, RedoButton, AddRowButton, AddColumnButton, SaveTableButton })
            element.Visibility = tableOnly;
        SaveAsButton.Visibility = kind == MediaKind.None ? Visibility.Collapsed : Visibility.Visible;
        PrintButton.Visibility = CanPrint ? Visibility.Visible : Visibility.Collapsed;

        UpdateNavigationButtons();
        var name = _currentPath is null || kind == MediaKind.None ? null : Path.GetFileName(_currentPath);
        TitleText.Text = name ?? "";
        Title = name is null ? WindowTitle : $"{name} - {WindowTitle}";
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
        if (_frames is not null)
        {
            _animationTimer.IsEnabled = !_animationTimer.IsEnabled;
            ShowStatus(_animationTimer.IsEnabled ? "재생" : "일시정지");
            return;
        }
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

    /// <summary>같은 폴더에서 지금 보고 있는 것과 같은 종류(동영상/사진/문서)의 파일을 탐색기 순서로 모으고, 지금 파일의 위치를 함께 돌려준다.</summary>
    private (List<string> Files, int Index) GetSiblings()
    {
        var current = _pendingPath ?? (_kind == MediaKind.None ? null : _currentPath);
        if (current is null || Path.GetDirectoryName(current) is not { } folder) return ([], -1);
        var kind = KindOf(current);
        var files = Directory.EnumerateFiles(folder)
            .Where(f => KindOf(f) == kind)
            .Order(NaturalFileNameComparer.Instance)
            .ToList();
        return (files, files.FindIndex(f => string.Equals(f, current, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>파일을 열 때와 같은 순서(동영상 엔진 → 사진 디코더 → 문서 엔진)로 종류를 정한다.</summary>
    private MediaKind KindOf(string path)
    {
        var extension = Path.GetExtension(path);
        if (_plugins.FindVideo(extension) is not null) return MediaKind.Video;
        if (_plugins.FindImage(extension) is not null) return MediaKind.Image;
        if (_plugins.FindDocument(extension) is not null) return MediaKind.Document;
        if (_plugins.FindTable(extension) is not null) return MediaKind.Table;
        return MediaKind.None;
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
        if (!_statusTimer.IsEnabled && _busyText is null) StatusText.Text = text;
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
        var document = _plugins.DocumentRenderers.SelectMany(p => p.Extensions).Distinct().ToList();
        var table = _plugins.TableFormats.SelectMany(p => p.Extensions).Distinct().ToList();
        static string Pattern(IEnumerable<string> extensions) => string.Join(";", extensions.Select(e => "*" + e));

        var filters = new List<string> { $"지원하는 모든 파일|{Pattern(video.Concat(image).Concat(document).Concat(table))}" };
        if (video.Count > 0) filters.Add($"동영상·음악|{Pattern(video)}");
        if (image.Count > 0) filters.Add($"사진|{Pattern(image)}");
        if (document.Count > 0) filters.Add($"문서|{Pattern(document)}");
        if (table.Count > 0) filters.Add($"표|{Pattern(table)}");
        filters.Add("모든 파일|*.*");

        var dialog = new OpenFileDialog { Filter = string.Join("|", filters) };
        if (_currentPath is not null) dialog.InitialDirectory = Path.GetDirectoryName(_currentPath);
        if (dialog.ShowDialog(this) == true) OpenFile(dialog.FileName);
    }

    // 제목 표시줄을 어두운 조작바와 같은 색으로 맞춘다(Windows 11 22000 이상, 그 아래에서는 무시된다).
    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        ApplyTitleBarColors();
    }

    /// <summary>창 제목 줄을 지금 테마의 막대 색과 글자색에 맞춘다. 테마를 바꾼 뒤에도 부른다.</summary>
    private void ApplyTitleBarColors()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        static int Rgb(System.Windows.Media.Color c) => c.R | c.G << 8 | c.B << 16;
        var bar = ((System.Windows.Media.SolidColorBrush)FindResource("BarBrush")).Color;
        var text = ((System.Windows.Media.SolidColorBrush)FindResource("TextPrimaryBrush")).Color;
        NativeMethods.SetDwmInt(hwnd, NativeMethods.DwmUseImmersiveDarkMode, Themes.Current.Dark ? 1 : 0);
        NativeMethods.SetDwmInt(hwnd, NativeMethods.DwmCaptionColor, Rgb(bar));
        NativeMethods.SetDwmInt(hwnd, NativeMethods.DwmTextColor, Rgb(text));
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        // 표에서는 글자·방향키·Enter를 칸 편집에 써야 하므로 표 전용 키만 가로챈다.
        if (_kind == MediaKind.Table)
        {
            if (HandleTableKey(e)) e.Handled = true;
            return;
        }
        if (HandleStampKey(e))
        {
            e.Handled = true;
            return;
        }
        var video = _kind == MediaKind.Video;
        var document = _kind == MediaKind.Document;
        switch (e.Key)
        {
            case Key.O when Keyboard.Modifiers.HasFlag(ModifierKeys.Control): ShowOpenDialog(); break;
            case Key.S when Keyboard.Modifiers.HasFlag(ModifierKeys.Control): ShowSaveMenu(); break;
            case Key.P when Keyboard.Modifiers.HasFlag(ModifierKeys.Control): Print(); break;
            case Key.Space: TogglePlay(); break;
            case Key.Left: if (video) SeekBy(-5); else if (document) GoToPage(_page - 1); else Navigate(-1); break;
            case Key.Right: if (video) SeekBy(5); else if (document) GoToPage(_page + 1); else Navigate(1); break;
            case Key.Home when document: GoToPage(0); break;
            case Key.End when document: GoToPage(int.MaxValue); break;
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
        if (e.ClickCount == 2 && _kind != MediaKind.Table) ToggleFullscreen();
    }

    private void OnStageWheel(object sender, MouseWheelEventArgs e)
    {
        if (_kind == MediaKind.Image) Navigate(e.Delta > 0 ? -1 : 1);
        else if (_kind == MediaKind.Document) GoToPage(_page + (e.Delta > 0 ? -1 : 1));
    }

    private void OnStageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_kind != MediaKind.Document) return;
        _resizeTimer.Stop();
        _resizeTimer.Start();
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        var files = e.Data.GetData(DataFormats.FileDrop) as string[];
        e.Effects = files is { Length: > 0 } ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
        if (files is { Length: > 0 }) ShowDropHint(files);
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        HideDropHint();
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } files) return;
        if (TryDropStamps(files, e)) return;
        OpenFile(files[0]);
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
    private void OnPrevPageClick(object sender, RoutedEventArgs e) => GoToPage(_page - 1);
    private void OnNextPageClick(object sender, RoutedEventArgs e) => GoToPage(_page + 1);
    private void OnSaveAsClick(object sender, RoutedEventArgs e) => ShowSaveMenu();

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!_closingForUpdate && (!ConfirmLeaveTable() || !ConfirmLeaveStamps(Close)))
        {
            e.Cancel = true;
            return;
        }
        _uiTimer.Stop();
        _statusTimer.Stop();
        _animationTimer.Stop();
        _closing.Cancel();
        _document?.Dispose();
        _plugins.Dispose();
    }
}
