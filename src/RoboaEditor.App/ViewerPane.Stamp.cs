using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Rectangle = System.Windows.Shapes.Rectangle;
using RoboaEditor.Core;
using Microsoft.Win32;

namespace RoboaEditor.App;

/// <summary>
/// 문서·사진 위에 도장, 서명, 로고 같은 그림을 얹는 기능. 얹은 그림은 원본 파일을 건드리지 않고,
/// 저장할 때 쪽마다 그림으로 그려 합친 뒤 문서는 PDF로, 사진은 PNG·JPG·PDF로 따로 저장한다.
/// </summary>
public partial class ViewerPane
{
    // 처음 놓을 때 쪽 너비에 대한 도장 너비. A4에서 약 38mm로, 흔한 도장 크기다.
    private const double DefaultStampWidth = 0.18;
    private const double MinimumStampPixels = 12;

    private readonly List<PlacedStamp> _stamps = [];
    private readonly Dictionary<string, StampImage> _stampImages = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<PlacedStamp, FrameworkElement> _stampElements = [];
    private PlacedStamp? _selectedStamp;
    private bool _stampsDirty;
    private bool _updatingStampEditor;

    // 끌어서 옮기거나 크기를 바꾸는 중인 도장과 시작할 때의 값
    private PlacedStamp? _draggingStamp;
    private bool _resizingStamp;
    private Point _dragStart;
    private Rect _dragBounds;

    private bool StampMode => StampPanel.Visibility == Visibility.Visible;
    private bool CanStamp => _kind is MediaKind.Image or MediaKind.Document;

    private void ShowStampPanel(bool show)
    {
        if (show && !CanStamp) return;
        StampPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        UpdateEditButton();
        // 편집기로 보던 문서는 도장을 넣는 동안 쪽 보기로 바꾼다.
        if (_webActive)
        {
            UpdateWebEditorSurface();
            UpdateTextEditUi();
        }
        // 도장 층은 도장 모드에서만 빈 곳 클릭(고른 것 풀기)을 받는다.
        StampLayer.Background = show ? Brushes.Transparent : null;
        if (show)
        {
            // 움직이는 그림은 지금 장면에 찍도록 멈춘다.
            if (_frames is not null) _animationTimer.Stop();
            StampSaveText.Text = _kind == MediaKind.Document ? "도장 찍은 PDF로 저장" : "도장 찍은 그림 저장";
            LoadStampGallery();
        }
        else SelectStamp(null);
        RefreshStamps();
    }

    private void LoadStampGallery()
    {
        StampGallery.Children.Clear();
        foreach (var file in StampLibrary.Files())
        {
            var thumbnail = LoadThumbnail(file);
            if (thumbnail is null) continue;
            var tile = new Border
            {
                Width = 76,
                Height = 76,
                Margin = new Thickness(0, 0, 8, 8),
                CornerRadius = new CornerRadius(14),
                Background = new SolidColorBrush(Color.FromRgb(0xF4, 0xF4, 0xF6)),
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(2),
                Cursor = Cursors.Hand,
                ToolTip = $"{Path.GetFileName(file)} · 누르면 지금 쪽에 놓아요",
                Child = new Image { Source = thumbnail, Margin = new Thickness(8), Stretch = Stretch.Uniform },
            };
            tile.MouseEnter += (_, _) => tile.BorderBrush = (Brush)FindResource("AccentBrush");
            tile.MouseLeave += (_, _) => tile.BorderBrush = Brushes.Transparent;
            tile.MouseLeftButtonUp += (_, _) => PlaceStamp(file);
            var remove = new MenuItem { Header = "목록에서 빼기" };
            remove.Click += (_, _) =>
            {
                try { StampLibrary.Remove(file); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ShowStatus($"빼지 못했어요: {ex.Message}"); }
                LoadStampGallery();
            };
            tile.ContextMenu = new ContextMenu { Items = { remove } };
            StampGallery.Children.Add(tile);
        }
        StampEmptyText.Visibility = StampGallery.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static BitmapImage? LoadThumbnail(string file)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = new Uri(file);
            image.DecodePixelWidth = 128;
            // 파일을 잡고 있지 않도록 바로 읽어 들인다.
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or FileFormatException or UriFormatException)
        {
            return null;
        }
    }

    private void OnStampAddClick(object sender, RoutedEventArgs e)
    {
        var extensions = _plugins.ImageDecoders.SelectMany(p => p.Extensions).Distinct().Select(x => "*" + x);
        var dialog = new OpenFileDialog
        {
            Title = "도장·서명·로고 그림 고르기",
            Filter = $"그림|{string.Join(";", extensions)}",
            Multiselect = true,
        };
        if (dialog.ShowDialog(Host) != true) return;
        string? first = null;
        foreach (var file in dialog.FileNames)
        {
            try
            {
                if (LoadStampImage(file) is null) throw new NotSupportedException("그림으로 읽을 수 없어요");
                var saved = StampLibrary.Add(file);
                first ??= saved;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                ShowStatus($"{Path.GetFileName(file)}을(를) 추가하지 못했어요: {ex.Message}");
            }
        }
        LoadStampGallery();
        if (first is not null) PlaceStamp(first);
    }

    /// <summary>끌어다 놓은 파일 가운데 지금 화면에 도장으로 넣을 그림. 도장을 넣을 수 없는 화면이면 비어 있다.</summary>
    private List<string> StampImagesIn(string[] files) =>
        CanStamp && (StampMode || _kind == MediaKind.Document)
            ? files.Where(f => _plugins.FindImage(Path.GetExtension(f)) is not null).ToList()
            : [];

    /// <summary>
    /// 끌어다 놓은 파일이 그림이고 도장을 넣을 수 있는 상태(문서를 보는 중이거나 도장 패널이 열림)면 놓은 자리에 도장으로 놓는다.
    /// 처리했으면 true를 돌려주고, 아니면 파일을 여는 원래 동작에 맡긴다.
    /// </summary>
    private bool TryDropStamps(string[] files, DragEventArgs e)
    {
        var images = StampImagesIn(files);
        if (images.Count == 0) return false;

        // 패널을 열면 쪽 크기가 바뀌므로, 놓은 자리는 미리 쪽 크기에 대한 비율로 바꿔 둔다.
        var point = e.GetPosition(StampLayer);
        double width = StampLayer.ActualWidth, height = StampLayer.ActualHeight;
        Point? center = width > 0 && height > 0 && point.X >= 0 && point.Y >= 0 && point.X <= width && point.Y <= height
            ? new Point(point.X / width, point.Y / height)
            : null;
        if (!StampMode) ShowStampPanel(true);
        for (var n = 0; n < images.Count; n++)
        {
            try
            {
                if (LoadStampImage(images[n]) is null) throw new NotSupportedException("그림으로 읽을 수 없어요");
                var saved = StampLibrary.Add(images[n]);
                // 여러 장을 한꺼번에 놓으면 겹치지 않게 조금씩 비껴 놓는다.
                PlaceStamp(saved, center is { } c ? new Point(c.X + n * 0.03, c.Y + n * 0.03) : null);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                ShowStatus($"{Path.GetFileName(images[n])}을(를) 도장으로 넣지 못했어요: {ex.Message}");
            }
        }
        LoadStampGallery();
        return true;
    }

    private StampImage? LoadStampImage(string path)
    {
        if (_stampImages.TryGetValue(path, out var cached)) return cached;
        try
        {
            var decoded = _plugins.FindImage(Path.GetExtension(path))?.Decode(path) as BitmapSource;
            if (decoded is null) return null;
            if (!decoded.IsFrozen) decoded.Freeze();
            return _stampImages[path] = new StampImage(path, decoded);
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or FileFormatException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>그림을 도장으로 놓는다. center는 쪽 크기에 대한 비율로 준 가운데 자리이고, 없으면 쪽 가운데에 놓는다.</summary>
    private void PlaceStamp(string file, Point? center = null)
    {
        if (!CanStamp || StampLayer.ActualWidth < 1 || LoadStampImage(file) is not { } image)
        {
            if (CanStamp) ShowStatus("그림을 열지 못했어요");
            return;
        }
        var aspect = image.Original.PixelHeight / (double)Math.Max(1, image.Original.PixelWidth);
        var pageAspect = StampLayer.ActualWidth / StampLayer.ActualHeight;
        var height = DefaultStampWidth * aspect * pageAspect;
        var stamp = new PlacedStamp(image)
        {
            Page = _kind == MediaKind.Document ? _page : 0,
            Width = DefaultStampWidth,
            X = (center?.X ?? 0.5) - DefaultStampWidth / 2,
            Y = Math.Max(center is null ? 0 : -height / 2, (center?.Y ?? 0.5) - height / 2),
            // 투명한 부분이 없는 그림(스캔한 도장, 사진으로 찍은 서명 등)은 배경을 지우고 시작한다.
            RemoveBackground = !HasTransparency(image.Original),
        };
        _stamps.Add(stamp);
        _stampsDirty = true;
        SelectStamp(stamp);
        ShowStatus("끌어서 자리를 잡고, 오른쪽 아래 모서리로 크기를 맞추세요");
    }

    // 투명도를 담을 수 있는 픽셀 형식. 팔레트 그림은 팔레트에 투명색이 있을 수 있다.
    private static readonly PixelFormat[] AlphaFormats =
    [
        PixelFormats.Bgra32, PixelFormats.Pbgra32, PixelFormats.Rgba64, PixelFormats.Prgba64,
        PixelFormats.Rgba128Float, PixelFormats.Prgba128Float,
        PixelFormats.Indexed1, PixelFormats.Indexed2, PixelFormats.Indexed4, PixelFormats.Indexed8,
    ];

    private static bool HasTransparency(BitmapSource image)
    {
        if (!AlphaFormats.Contains(image.Format)) return false;
        var converted = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[converted.PixelWidth * converted.PixelHeight * 4];
        converted.CopyPixels(pixels, converted.PixelWidth * 4, 0);
        for (var i = 3; i < pixels.Length; i += 4)
            if (pixels[i] < 250) return true;
        return false;
    }

    private void SelectStamp(PlacedStamp? stamp)
    {
        _selectedStamp = stamp;
        StampEditor.Visibility = stamp is null ? Visibility.Collapsed : Visibility.Visible;
        if (stamp is not null)
        {
            _updatingStampEditor = true;
            StampBackgroundCheck.IsChecked = stamp.RemoveBackground;
            StampAllPagesCheck.IsChecked = stamp.AllPages;
            StampAllPagesCheck.IsEnabled = _kind == MediaKind.Document && (_document?.PageCount ?? 1) > 1;
            StampOpacitySlider.Value = stamp.Opacity * 100;
            StampRotationSlider.Value = stamp.Rotation;
            _updatingStampEditor = false;
        }
        RefreshStamps();
    }

    /// <summary>지금 쪽에 놓인 도장을 다시 그린다. 쪽을 넘기거나 쪽 크기가 바뀔 때 부른다.</summary>
    private void RefreshStamps()
    {
        StampLayer.Children.Clear();
        _stampElements.Clear();
        if (!CanStamp || StampLayer.ActualWidth < 1 || StampLayer.ActualHeight < 1) return;
        var page = _kind == MediaKind.Document ? _page : 0;
        foreach (var stamp in _stamps.Where(s => s.IsOn(page)))
        {
            var element = BuildStampElement(stamp);
            _stampElements[stamp] = element;
            StampLayer.Children.Add(element);
            LayoutStamp(stamp, element);
        }
    }

    private FrameworkElement BuildStampElement(PlacedStamp stamp)
    {
        var selected = StampMode && stamp == _selectedStamp;
        var frame = new Grid
        {
            Background = Brushes.Transparent,
            RenderTransformOrigin = new Point(0.5, 0.5),
            IsHitTestVisible = StampMode,
            Cursor = Cursors.SizeAll,
        };
        frame.Children.Add(new Image { Source = stamp.Source, Stretch = Stretch.Fill, Opacity = stamp.Opacity });
        if (selected)
        {
            var accent = (Brush)FindResource("AccentBrush");
            frame.Children.Add(new Rectangle
            {
                Stroke = accent,
                StrokeThickness = 1.5,
                StrokeDashArray = [4, 3],
                Margin = new Thickness(-3),
                IsHitTestVisible = false,
            });
            var handle = new Border
            {
                Width = 14,
                Height = 14,
                Margin = new Thickness(0, 0, -9, -9),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Background = accent,
                BorderBrush = Brushes.White,
                BorderThickness = new Thickness(1.5),
                CornerRadius = new CornerRadius(7),
                Cursor = Cursors.SizeNWSE,
                ToolTip = "끌어서 크기 바꾸기",
            };
            handle.MouseLeftButtonDown += (_, e) => BeginStampDrag(stamp, handle, e, resize: true);
            handle.MouseMove += (_, e) => ContinueStampDrag(e);
            handle.MouseLeftButtonUp += (_, e) => EndStampDrag(handle, e);
            frame.Children.Add(handle);
        }
        frame.MouseLeftButtonDown += (_, e) => BeginStampDrag(stamp, frame, e, resize: false);
        frame.MouseMove += (_, e) => ContinueStampDrag(e);
        frame.MouseLeftButtonUp += (_, e) => EndStampDrag(frame, e);
        return frame;
    }

    private void LayoutStamp(PlacedStamp stamp, FrameworkElement element)
    {
        var bounds = stamp.Bounds(StampLayer.ActualWidth, StampLayer.ActualHeight);
        element.Width = Math.Max(1, bounds.Width);
        element.Height = Math.Max(1, bounds.Height);
        element.RenderTransform = new RotateTransform(stamp.Rotation);
        Canvas.SetLeft(element, bounds.X);
        Canvas.SetTop(element, bounds.Y);
        if (element is Grid grid && grid.Children.Count > 0 && grid.Children[0] is Image image)
        {
            image.Source = stamp.Source;
            image.Opacity = stamp.Opacity;
        }
    }

    private void BeginStampDrag(PlacedStamp stamp, FrameworkElement captureTarget, MouseButtonEventArgs e, bool resize)
    {
        if (!StampMode) return;
        e.Handled = true;
        if (stamp != _selectedStamp)
        {
            SelectStamp(stamp);
            // 새로 그린 요소로 이어서 끌 수 있게 바뀐 요소를 붙잡는다.
            captureTarget = _stampElements.GetValueOrDefault(stamp) ?? captureTarget;
        }
        _draggingStamp = stamp;
        _resizingStamp = resize;
        _dragStart = e.GetPosition(StampLayer);
        _dragBounds = stamp.Bounds(StampLayer.ActualWidth, StampLayer.ActualHeight);
        captureTarget.CaptureMouse();
    }

    private void ContinueStampDrag(MouseEventArgs e)
    {
        if (_draggingStamp is not { } stamp || e.LeftButton != MouseButtonState.Pressed) return;
        double width = StampLayer.ActualWidth, height = StampLayer.ActualHeight;
        var point = e.GetPosition(StampLayer);
        var delta = point - _dragStart;
        if (_resizingStamp)
        {
            // 비율을 지키며 가로·세로 중 더 많이 끈 쪽을 따른다.
            var aspect = _dragBounds.Height / Math.Max(1, _dragBounds.Width);
            var grow = Math.Max(delta.X, delta.Y / Math.Max(0.01, aspect));
            var newWidth = Math.Clamp(_dragBounds.Width + grow, MinimumStampPixels, width * 1.5);
            stamp.Width = newWidth / width;
        }
        else
        {
            stamp.X = Math.Clamp((_dragBounds.X + delta.X) / width, -_dragBounds.Width / width * 0.9, 0.98);
            stamp.Y = Math.Clamp((_dragBounds.Y + delta.Y) / height, -_dragBounds.Height / height * 0.9, 0.98);
        }
        _stampsDirty = true;
        if (_stampElements.GetValueOrDefault(stamp) is { } element) LayoutStamp(stamp, element);
        e.Handled = true;
    }

    private void EndStampDrag(FrameworkElement captureTarget, MouseButtonEventArgs e)
    {
        if (_draggingStamp is null) return;
        _draggingStamp = null;
        captureTarget.ReleaseMouseCapture();
        e.Handled = true;
    }

    private void OnStampLayerMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!StampMode) return;
        SelectStamp(null);
        e.Handled = true;
    }

    private void OnStampLayerSizeChanged(object sender, SizeChangedEventArgs e) => RefreshStamps();

    private void OnStampOptionChanged(object sender, RoutedEventArgs e)
    {
        if (_updatingStampEditor || _selectedStamp is not { } stamp) return;
        stamp.RemoveBackground = StampBackgroundCheck.IsChecked == true;
        stamp.AllPages = StampAllPagesCheck.IsChecked == true;
        if (!stamp.AllPages) stamp.Page = _kind == MediaKind.Document ? _page : 0;
        _stampsDirty = true;
        RefreshStamps();
    }

    private void OnStampSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingStampEditor || _selectedStamp is not { } stamp) return;
        stamp.Opacity = StampOpacitySlider.Value / 100;
        stamp.Rotation = StampRotationSlider.Value;
        _stampsDirty = true;
        if (_stampElements.GetValueOrDefault(stamp) is { } element) LayoutStamp(stamp, element);
    }

    private void DeleteSelectedStamp()
    {
        if (_selectedStamp is not { } stamp) return;
        _stamps.Remove(stamp);
        _stampsDirty = _stamps.Count > 0;
        SelectStamp(null);
    }

    private void OnStampDeleteClick(object sender, RoutedEventArgs e) => DeleteSelectedStamp();
    /// <summary>
    /// 고치기·도장 단추. 지금 파일로 할 수 있는 것(글 고치기, 도장 넣기)을 메뉴로 띄운다.
    /// 둘 중 하나를 하는 중이면 단추가 켜진 모양이고, 메뉴에는 끝내기가 나온다.
    /// </summary>
    private void OnEditButtonClick(object sender, RoutedEventArgs e)
    {
        UpdateEditButton();
        var menu = new ContextMenu { PlacementTarget = EditButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        if (_webActive && !StampMode) menu.Items.Add(Item("저장 (Ctrl+S)", () => _ = SaveWebEditorAsync(), _webDirty));
        if (_kind == MediaKind.Document && CanEditText)
        {
            if (TextEditing)
            {
                menu.Items.Add(Item("저장 (Ctrl+S)", () => SaveText(), _textDirty));
                menu.Items.Add(Item("고치기 끝내기", () => _ = SetTextEditingAsync(false)));
            }
            else menu.Items.Add(Item("글 고치기", () => _ = SetTextEditingAsync(true)));
        }
        if (CanStamp && !TextEditing)
        {
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            menu.Items.Add(StampMode
                ? Item("도장 넣기 닫기", () => ShowStampPanel(false))
                : Item("도장·서명·로고 넣기", () => ShowStampPanel(true)));
        }
        if (menu.Items.Count == 0) return;
        menu.IsOpen = true;
    }

    /// <summary>고치기·도장 단추를 지금 파일과 하는 일에 맞춘다.</summary>
    private void UpdateEditButton()
    {
        var document = _kind == MediaKind.Document;
        EditButton.Visibility = CanStamp || (document && CanEditText) ? Visibility.Visible : Visibility.Collapsed;
        EditButton.IsChecked = StampMode || TextEditing;
    }
    private void OnStampCloseClick(object sender, RoutedEventArgs e) => ShowStampPanel(false);
    private void OnStampSaveClick(object sender, RoutedEventArgs e) => SaveStamped();

    /// <summary>도장 모드에서 쓰는 키. 도장을 골랐으면 방향키는 쪽 넘기기 대신 도장을 1픽셀(Shift는 10픽셀)씩 옮긴다.</summary>
    private bool HandleStampKey(KeyEventArgs e)
    {
        if (!StampMode) return false;
        var selected = _selectedStamp;
        var step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
        switch (e.Key)
        {
            case Key.Delete when selected is not null:
                DeleteSelectedStamp();
                return true;
            case Key.Escape:
                if (selected is not null) SelectStamp(null);
                else ShowStampPanel(false);
                return true;
            case Key.Left or Key.Right or Key.Up or Key.Down when selected is not null && StampLayer.ActualWidth > 0:
                var dx = e.Key == Key.Left ? -step : e.Key == Key.Right ? step : 0;
                var dy = e.Key == Key.Up ? -step : e.Key == Key.Down ? step : 0;
                selected.X += dx / StampLayer.ActualWidth;
                selected.Y += dy / StampLayer.ActualHeight;
                _stampsDirty = true;
                if (_stampElements.GetValueOrDefault(selected) is { } element) LayoutStamp(selected, element);
                return true;
            default:
                return false;
        }
    }

    /// <summary>다른 파일을 열거나 창을 닫기 전에 저장하지 않은 도장이 있으면 묻는다. 저장을 고르면 저장이 끝난 뒤 then을 부른다.</summary>
    private bool ConfirmLeaveStamps(Action then)
    {
        if (!_stampsDirty || _stamps.Count == 0) return true;
        var answer = MessageBox.Show(Host, "도장을 넣은 내용을 아직 저장하지 않았어요. 저장할까요?", AppTitle,
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (answer == MessageBoxResult.No)
        {
            _stampsDirty = false;
            return true;
        }
        if (answer == MessageBoxResult.Yes) SaveStamped(then);
        return false;
    }

    private void ClearStamps()
    {
        _stamps.Clear();
        _stampsDirty = false;
        _selectedStamp = null;
        _draggingStamp = null;
        StampEditor.Visibility = Visibility.Collapsed;
        StampLayer.Children.Clear();
        _stampElements.Clear();
    }

    /// <summary>도장을 찍어 저장한다. 문서는 PDF로, 사진은 PNG·JPG·PDF 중 고른 형식으로 저장한다.</summary>
    private void SaveStamped(Action? then = null)
    {
        if (_currentPath is not { } source || _converting) return;
        if (_stamps.Count == 0)
        {
            ShowStatus("넣은 도장이 없어요. 오른쪽 목록에서 그림을 눌러 넣어 주세요");
            return;
        }
        // 저장하는 동안 도장을 옮겨도 저장 결과가 바뀌지 않도록 지금 상태를 떠 둔다.
        var stamps = _stamps.Select(s => new PlacedStamp(s.Image)
        {
            Page = s.Page, AllPages = s.AllPages, X = s.X, Y = s.Y, Width = s.Width,
            Rotation = s.Rotation, Opacity = s.Opacity, RemoveBackground = s.RemoveBackground,
        }).ToList();

        if (_kind == MediaKind.Document && _plugins.FindDocument(Path.GetExtension(source)) is { } renderer)
        {
            if (AskSavePath(source, ".pdf", "PDF 문서", "-도장") is not { } output) return;
            _ = RunConversionAsync("도장 찍은 PDF를 만드는 중", "PDF를 만들지 못했어요", async (progress, token) =>
            {
                try
                {
                    using var document = await Task.Run(() => renderer.Open(source), token);
                    using var writer = new PdfWriter(output);
                    for (var i = 0; i < document.PageCount; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        var page = i;
                        var size = document.GetPageSize(page);
                        var scale = Math.Min(PageExportScale, PageExportMaxPixels / Math.Max(size.Width, size.Height));
                        var image = await Task.Run(() => document.RenderPage(page, scale), token);
                        var onPage = stamps.Where(s => s.IsOn(page)).ToList();
                        var composed = onPage.Count == 0 ? image : StampImaging.Compose(image, onPage);
                        var jpeg = await Task.Run(() => ImageFiles.EncodeJpeg(composed), token);
                        writer.AddJpegPage(jpeg, composed.PixelWidth, composed.PixelHeight, size);
                        progress.Report((i + 1.0) / document.PageCount);
                    }
                }
                catch
                {
                    File.Delete(output);
                    throw;
                }
                StampsSaved(then);
                return $"저장했어요: {Path.GetFileName(output)}";
            });
            return;
        }

        if (_kind == MediaKind.Image && ImageView.Source is BitmapSource picture)
        {
            var folder = Path.GetDirectoryName(source)!;
            var dialog = new SaveFileDialog
            {
                InitialDirectory = folder,
                FileName = Path.GetFileName(ImageFiles.UniquePath(Path.Combine(folder, Path.GetFileNameWithoutExtension(source) + "-도장.png"))),
                Filter = "PNG 사진|*.png|JPG 사진|*.jpg|PDF 문서|*.pdf",
                AddExtension = true,
            };
            if (dialog.ShowDialog(Host) != true) return;
            var output = dialog.FileName;
            _ = RunConversionAsync("도장 찍은 그림을 저장하는 중", "저장하지 못했어요", async (_, token) =>
            {
                var composed = StampImaging.Compose(picture, stamps);
                await Task.Run(() =>
                {
                    if (Path.GetExtension(output).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
                    {
                        using var writer = new PdfWriter(output);
                        writer.AddJpegPage(ImageFiles.EncodeJpeg(composed), composed.PixelWidth, composed.PixelHeight);
                    }
                    else ImageFiles.Save(composed, output);
                }, token);
                StampsSaved(then);
                return $"저장했어요: {Path.GetFileName(output)}";
            });
        }
    }

    private void StampsSaved(Action? then)
    {
        _stampsDirty = false;
        if (then is not null) Dispatcher.BeginInvoke(then);
    }
}
