using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using RoboaEditor.Core;

namespace RoboaEditor.App;

/// <summary>
/// 동영상 구간 잘라 저장. 오른쪽 패널에서 시작·끝을 정하면 재생 막대에 구간을 칠하고 그 구간만 반복 재생하며,
/// 고른 형식(GIF는 초당 프레임과 가로 크기도)으로 그 구간만 저장한다.
/// </summary>
public partial class ViewerPane
{
    private const double DefaultClipLength = 5;
    private const double MinimumClipLength = 0.1;
    private static readonly int[] ClipFpsOptions = [10, 15, 24, 30];
    private static readonly int[] ClipWidthOptions = [320, 480, 640, 0];

    private double _clipStart;
    private double _clipEnd;
    private double _clipLastPosition;
    // 재생 위치를 자주 보아야 구간 끝에서 늦지 않게 처음으로 돌아간다.
    private DispatcherTimer? _clipTimer;

    private bool ClipMode => ClipPanel.Visibility == Visibility.Visible;

    private bool CanClip =>
        _kind == MediaKind.Video && _currentPath is { } path && !IsAudio(path) && _plugins.FindEncoder(Path.GetExtension(path)) is not null;

    private void OnClipButtonClick(object sender, RoutedEventArgs e) => ShowClipPanel(!ClipMode);

    private void OnClipCloseClick(object sender, RoutedEventArgs e) => ShowClipPanel(false);

    /// <summary>패널을 열거나 닫는다. 열 때는 지금 위치부터 5초를 구간으로 잡는다.</summary>
    private void ShowClipPanel(bool show)
    {
        if (show && (!CanClip || _video is null)) show = false;
        ClipPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        ClipBand.Visibility = ClipPanel.Visibility;
        UpdateClipButton();
        if (!show)
        {
            _clipTimer?.Stop();
            return;
        }
        var duration = _video!.Duration;
        _clipStart = Math.Max(0, _video.Position);
        _clipEnd = duration > 0 ? Math.Min(duration, _clipStart + DefaultClipLength) : _clipStart + DefaultClipLength;
        if (duration > 0 && _clipEnd - _clipStart < MinimumClipLength) _clipStart = Math.Max(0, _clipEnd - DefaultClipLength);
        _clipLastPosition = _video.Position;
        BuildClipChoices();
        UpdateClipUi();
        if (_clipTimer is null)
        {
            _clipTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
            _clipTimer.Tick += (_, _) => LoopClip();
        }
        _clipTimer.Start();
    }

    private void UpdateClipButton()
    {
        ClipButton.Visibility = CanClip ? Visibility.Visible : Visibility.Collapsed;
        ClipButton.IsChecked = ClipMode;
    }

    /// <summary>구간 안에서 재생하다 끝을 넘으면 시작으로 돌아간다. 구간 밖으로 직접 옮긴 위치는 그대로 둔다.</summary>
    private void LoopClip()
    {
        if (!ClipMode || _video is null || _kind != MediaKind.Video) return;
        var position = _video.Position;
        if (ClipLoopCheck.IsChecked == true && !_video.IsPaused && _clipLastPosition >= _clipStart && _clipLastPosition < _clipEnd
            && position >= _clipEnd)
        {
            _video.Seek(_clipStart, relative: false);
            position = _clipStart;
        }
        _clipLastPosition = position;
    }

    private void OnClipLoopClick(object sender, RoutedEventArgs e)
    {
        if (ClipLoopCheck.IsChecked == true && _video is not null) _video.Seek(_clipStart, relative: false);
    }

    private void OnClipStartHereClick(object sender, RoutedEventArgs e) => SetClipStartHere();

    private void OnClipEndHereClick(object sender, RoutedEventArgs e) => SetClipEndHere();

    private void SetClipStartHere()
    {
        if (_video is null) return;
        SetClipRange(_video.Position, Math.Max(_clipEnd, _video.Position + MinimumClipLength));
        ShowStatus($"시작을 {FormatClipTime(_clipStart)}로 잡았어요");
    }

    private void SetClipEndHere()
    {
        if (_video is null) return;
        SetClipRange(Math.Min(_clipStart, _video.Position - MinimumClipLength), _video.Position);
        ShowStatus($"끝을 {FormatClipTime(_clipEnd)}로 잡았어요");
        ReplayClip();
    }

    /// <summary>
    /// 구간을 새로 정했으면 반복 재생일 때 시작으로 돌아가 바로 확인하게 한다. 재생 위치가 이미 구간 끝을 지났으면
    /// 끝을 넘는 순간을 볼 수 없어 반복이 걸리지 않기 때문이다.
    /// </summary>
    private void ReplayClip()
    {
        if (ClipLoopCheck.IsChecked != true || _video is null) return;
        _video.Seek(_clipStart, relative: false);
        _clipLastPosition = _clipStart;
    }

    /// <summary>구간을 영상 길이 안으로 맞춰 잡는다. 끝이 시작보다 앞서면 최소 길이만큼 띄운다.</summary>
    private void SetClipRange(double start, double end)
    {
        var duration = _video?.Duration ?? 0;
        var limit = duration > 0 ? duration : double.MaxValue;
        start = Math.Clamp(start, 0, Math.Max(0, limit - MinimumClipLength));
        end = Math.Clamp(end, start + MinimumClipLength, limit);
        _clipStart = start;
        _clipEnd = end;
        UpdateClipUi();
    }

    private void OnClipTimeKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape)) return;
        if (e.Key == Key.Escape) UpdateClipUi();
        else CommitClipTime((TextBox)sender);
        TakeKeyboardFocus();
        e.Handled = true;
    }

    private void OnClipTimeCommitted(object sender, KeyboardFocusChangedEventArgs e) => CommitClipTime((TextBox)sender);

    private void CommitClipTime(TextBox box)
    {
        if (!ClipMode) return;
        if (ParseClipTime(box.Text) is not { } seconds)
        {
            UpdateClipUi();
            return;
        }
        var start = _clipStart;
        var end = _clipEnd;
        if (box == ClipStartBox) SetClipRange(seconds, Math.Max(_clipEnd, seconds + MinimumClipLength));
        else SetClipRange(Math.Min(_clipStart, seconds - MinimumClipLength), seconds);
        if (start != _clipStart || end != _clipEnd) ReplayClip();
    }

    /// <summary>"1:05.5", "65.5", "0:01:05" 같은 글을 초로 읽는다. 읽지 못하면 null.</summary>
    private static double? ParseClipTime(string text)
    {
        var parts = text.Trim().Split(':');
        if (parts.Length is 0 or > 3) return null;
        var seconds = 0.0;
        foreach (var part in parts)
        {
            if (!double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || value < 0) return null;
            seconds = seconds * 60 + value;
        }
        return seconds;
    }

    private static string FormatClipTime(double seconds)
    {
        var time = TimeSpan.FromSeconds(Math.Max(0, seconds));
        var whole = time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss") : time.ToString(@"m\:ss");
        return $"{whole}.{time.Milliseconds / 100}";
    }

    private void UpdateClipUi()
    {
        ClipStartBox.Text = FormatClipTime(_clipStart);
        ClipEndBox.Text = FormatClipTime(_clipEnd);
        ClipLengthText.Text = $"길이 {_clipEnd - _clipStart:0.0}초";
        var gif = Settings.Current.ClipFormat != "mp4";
        ClipGifOptions.Visibility = gif ? Visibility.Visible : Visibility.Collapsed;
        ClipSaveText.Text = gif ? "GIF로 저장" : "MP4로 저장";
        ClipSaveButton.IsEnabled = !_converting;
        LayoutClipBand();
    }

    private void OnSeekBarSizeChanged(object sender, SizeChangedEventArgs e) => LayoutClipBand();

    /// <summary>재생 막대에서 구간에 해당하는 자리를 칠한다. 막대 끝의 손잡이 반 폭만큼은 값이 닿지 않으므로 빼고 잰다.</summary>
    private void LayoutClipBand()
    {
        if (!ClipMode || FindChild<Track>(SeekBar) is not { } track || track.ActualWidth < 1) return;
        var maximum = Math.Max(SeekBar.Maximum, 1);
        var thumb = track.Thumb?.ActualWidth ?? 0;
        var origin = track.TranslatePoint(new Point(0, 0), ClipBand).X + thumb / 2;
        var usable = Math.Max(0, track.ActualWidth - thumb);
        var left = origin + usable * Math.Clamp(_clipStart / maximum, 0, 1);
        var right = origin + usable * Math.Clamp(_clipEnd / maximum, 0, 1);
        const double height = 8;
        Canvas.SetLeft(ClipBandFill, left);
        Canvas.SetTop(ClipBandFill, Math.Max(0, (ClipBand.ActualHeight - height) / 2));
        ClipBandFill.Width = Math.Max(2, right - left);
        ClipBandFill.Height = height;
    }

    /// <summary>형식·초당 프레임·가로 크기 고르는 칩. 마지막으로 고른 값을 설정에 남겨 다음에도 그대로 쓴다.</summary>
    private void BuildClipChoices()
    {
        var settings = Settings.Current;
        FillChoices(ClipFormatChoices, [("gif", "GIF"), ("mp4", "MP4")], settings.ClipFormat == "mp4" ? "mp4" : "gif", value =>
        {
            settings.ClipFormat = value;
            settings.Save();
            UpdateClipUi();
        });
        FillChoices(ClipFpsChoices, ClipFpsOptions.Select(fps => (fps, $"{fps}")).ToList(),
            ClipFpsOptions.Contains(settings.ClipFps) ? settings.ClipFps : 15, value =>
            {
                settings.ClipFps = value;
                settings.Save();
            });
        FillChoices(ClipWidthChoices, ClipWidthOptions.Select(width => (width, width == 0 ? "원본" : $"{width}")).ToList(),
            ClipWidthOptions.Contains(settings.ClipWidth) ? settings.ClipWidth : 480, value =>
            {
                settings.ClipWidth = value;
                settings.Save();
            });
    }

    /// <summary>칩 여럿 가운데 하나만 켜지게 채운다.</summary>
    private void FillChoices<T>(Panel panel, IReadOnlyList<(T Value, string Label)> choices, T selected, Action<T> chosen)
    {
        panel.Children.Clear();
        var style = (Style)ClipPanel.FindResource("ClipChip");
        foreach (var (value, label) in choices)
        {
            var chip = new ToggleButton { Content = label, Style = style, IsChecked = EqualityComparer<T>.Default.Equals(value, selected) };
            chip.Click += (_, _) =>
            {
                foreach (var other in panel.Children.OfType<ToggleButton>()) other.IsChecked = other == chip;
                chosen(value);
            };
            panel.Children.Add(chip);
        }
    }

    private void OnClipSaveClick(object sender, RoutedEventArgs e)
    {
        if (!ClipMode || _currentPath is not { } path || _plugins.FindEncoder(Path.GetExtension(path)) is not { } encoder) return;
        var settings = Settings.Current;
        var gif = settings.ClipFormat != "mp4";
        ConvertVideo(encoder, path, gif ? EncodeFormat.Gif : EncodeFormat.Mp4, _clipStart, _clipEnd - _clipStart,
            gif ? settings.ClipFps : null, gif ? settings.ClipWidth : null);
    }
}
