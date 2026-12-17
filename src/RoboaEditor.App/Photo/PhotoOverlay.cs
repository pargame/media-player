using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RoboaEditor.App.Photo;

internal enum PhotoTool { None, Crop, Mosaic, Blur, Pen, Text, Rectangle, Ellipse, Arrow, Picture }

/// <summary>
/// 편집하는 사진 위에 같은 크기로 겹치는 층. 고른 도구에 따라 자를 네모를 잡거나, 끌어서 가리고 그리거나, 글씨를 놓는다.
/// 화면의 자리는 사진의 픽셀로 바꿔 다루고, 손을 떼면 고치기 하나(PhotoStep)를 만들어 내보낸다.
/// </summary>
internal sealed class PhotoOverlay : FrameworkElement
{
    private const double HandleSize = 12;

    private PhotoTool _tool;
    private Size _photo;
    private Rect _box;
    private double _zoom = 1;
    private ImageSource? _preview;
    private Point? _from;
    private Point _to;
    private Point? _hover;
    private readonly List<Point> _points = [];
    // 네모(자르기, 얹을 그림)에서 잡은 곳: -1~1의 두 값으로 왼쪽·가운데·오른쪽과 위·가운데·아래. 둘 다 0이면 통째로 옮긴다.
    private (int X, int Y)? _grip;
    private Rect _gripBox;

    /// <summary>손을 떼거나 눌러서 고치기 하나를 끝냈을 때.</summary>
    public event Action<PhotoStep>? Made;
    /// <summary>자를 네모나 얹을 그림의 크기가 바뀌었을 때.</summary>
    public event Action? BoxChanged;

    public Color Ink { get; set; } = Colors.Red;
    public bool Filled { get; set; }
    /// <summary>선 굵기와 가리는 세기. 1~100이고 사진 크기에 맞춰 픽셀로 바꾼다.</summary>
    public double Thickness { get; set; } = 25;
    public double Strength { get; set; } = 50;
    public string Words { get; set; } = "";
    public double WordSize { get; set; } = 30;
    public bool WordBold { get; set; } = true;
    public bool WordBack { get; set; }
    /// <summary>자를 네모의 가로÷세로. 없으면 자유롭게.</summary>
    public double? Ratio { get; private set; }
    public BitmapSource? Picture { get; private set; }
    public string PictureName { get; private set; } = "";
    public double PictureOpacity { get; set; } = 1;

    public Rect Box => _box;

    /// <summary>화면에서 사진을 키운 배율. 손잡이와 선이 함께 커지지 않게 나눠 그린다.</summary>
    public double Zoom
    {
        get => _zoom;
        set
        {
            _zoom = value;
            InvalidateVisual();
        }
    }

    /// <summary>사진 대신 보일 그림(색 보정을 미리 볼 때). 없으면 null.</summary>
    public void SetPreview(ImageSource? preview)
    {
        _preview = preview;
        UpdateVisibility();
        InvalidateVisual();
    }

    private void UpdateVisibility() => Visibility = _tool == PhotoTool.None && _preview is null ? Visibility.Collapsed : Visibility.Visible;

    public PhotoOverlay() => Visibility = Visibility.Collapsed;

    public PhotoTool Tool => _tool;

    public void Use(PhotoTool tool)
    {
        _tool = tool;
        _from = null;
        _grip = null;
        _hover = null;
        _points.Clear();
        UpdateVisibility();
        Cursor = tool == PhotoTool.Text ? Cursors.IBeam : tool is PhotoTool.Crop or PhotoTool.Picture ? Cursors.Arrow : Cursors.Cross;
        if (tool == PhotoTool.Crop) SetRatio(Ratio);
        InvalidateVisual();
    }

    /// <summary>사진이 바뀔 때마다 크기를 알려 준다. 크기가 달라졌으면 자를 네모를 다시 잡는다.</summary>
    public void SetPhoto(int width, int height)
    {
        var size = new Size(width, height);
        if (size == _photo) return;
        _photo = size;
        if (_tool == PhotoTool.Crop) SetRatio(Ratio);
        InvalidateVisual();
    }

    /// <summary>자를 네모를 그 비율로 사진 안에 가장 크게 잡는다.</summary>
    public void SetRatio(double? ratio)
    {
        Ratio = ratio;
        var width = _photo.Width;
        var height = _photo.Height;
        if (ratio is { } r)
        {
            if (width / r > height) width = height * r;
            else height = width / r;
        }
        _box = new Rect((_photo.Width - width) / 2, (_photo.Height - height) / 2, width, height);
        BoxChanged?.Invoke();
        InvalidateVisual();
    }

    /// <summary>얹을 그림을 사진 너비의 3분의 1 크기로 가운데에 놓는다. 끌어서 옮기고 모서리로 크기를 바꾼 뒤 붙인다.</summary>
    public void SetPicture(BitmapSource picture, string name)
    {
        Picture = picture;
        PictureName = name;
        var aspect = picture.PixelHeight / (double)picture.PixelWidth;
        var width = Math.Min(_photo.Width / 3, _photo.Height * 0.8 / aspect);
        _box = new Rect((_photo.Width - width) / 2, (_photo.Height - width * aspect) / 2, width, width * aspect);
        Use(PhotoTool.Picture);
    }

    public PhotoStep? BoxStep() => _tool switch
    {
        PhotoTool.Crop => PhotoSteps.Crop(_box),
        PhotoTool.Picture when Picture is { } picture => PhotoSteps.Overlay(picture, PictureName, _box.TopLeft, _box.Width, _box.Height, PictureOpacity, 0),
        _ => null,
    };

    // ---- 자리와 길이

    // 이 층의 한 칸이 사진의 몇 픽셀인지와, 화면의 한 칸이 사진의 몇 픽셀인지.
    private double Fit => ActualWidth > 0 && _photo.Width > 0 ? _photo.Width / ActualWidth : 1;
    private double Scale => Fit / _zoom;

    private Point OnPhoto(MouseEventArgs e)
    {
        var at = e.GetPosition(this);
        return new Point(at.X * Fit, at.Y * Fit);
    }

    private double Longest => Math.Max(_photo.Width, _photo.Height);
    private double PenWidth => Math.Max(1, Longest * (0.001 + Thickness / 100 * 0.019));

    private TextLook Look => new(Math.Max(4, _photo.Height * (0.015 + WordSize / 100 * 0.185)), Ink, Bold: WordBold,
        Background: WordBack ? (Ink.R * 0.3 + Ink.G * 0.59 + Ink.B * 0.11 > 140 ? Color.FromArgb(0xC0, 0, 0, 0) : Color.FromArgb(0xD8, 255, 255, 255)) : null);

    // ---- 마우스

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (_tool == PhotoTool.None) return;
        e.Handled = true;
        var at = OnPhoto(e);
        switch (_tool)
        {
            case PhotoTool.Crop or PhotoTool.Picture:
                _grip = GripAt(at);
                if (_grip is null && _tool == PhotoTool.Crop)
                {
                    // 네모 밖을 누르면 그 자리부터 새로 잡는다.
                    _box = new Rect(at, at);
                    _grip = (1, 1);
                }
                if (_grip is null) return;
                _gripBox = _box;
                _from = at;
                break;
            case PhotoTool.Text:
                if (Words.Trim().Length > 0) Made?.Invoke(PhotoSteps.Text(Words, TextCorner(at), Look));
                return;
            default:
                _from = _to = at;
                _points.Clear();
                _points.Add(at);
                break;
        }
        CaptureMouse();
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var at = OnPhoto(e);
        if (_from is not { } from)
        {
            if (_tool is PhotoTool.Crop or PhotoTool.Picture) Cursor = CursorFor(GripAt(at));
            _hover = at;
            if (_tool == PhotoTool.Text) InvalidateVisual();
            return;
        }
        e.Handled = true;
        if (_grip is { } grip) DragBox(grip, at - from);
        else
        {
            _to = KeyModifiers.Current.HasFlag(ModifierKeys.Shift) ? Straighten(from, at) : at;
            if (_tool == PhotoTool.Pen && (at - _points[^1]).Length > Scale) _points.Add(at);
        }
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        _hover = null;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_from is not { } from) return;
        e.Handled = true;
        _from = null;
        ReleaseMouseCapture();
        if (_grip is not null)
        {
            _grip = null;
            // 잘못 누른 것처럼 아주 작게 잡았으면 다시 전체로 둔다.
            if (_tool == PhotoTool.Crop && (_box.Width < 8 * Scale || _box.Height < 8 * Scale)) SetRatio(Ratio);
        }
        else if (StepFrom(from) is { } step) Made?.Invoke(step);
        _points.Clear();
        InvalidateVisual();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        _from = null;
        _grip = null;
        InvalidateVisual();
    }

    private PhotoStep? StepFrom(Point from)
    {
        if (_tool == PhotoTool.Pen) return PhotoSteps.Stroke([.. _points], Ink, PenWidth);
        var box = new Rect(from, _to);
        if ((_to - from).Length < 4 * Scale) return null;
        switch (_tool)
        {
            case PhotoTool.Mosaic or PhotoTool.Blur:
                if (box.Width < 2 * Scale || box.Height < 2 * Scale) return null;
                var small = Math.Min(box.Width, box.Height);
                return _tool == PhotoTool.Mosaic
                    ? PhotoSteps.Pixelate(Math.Max(Longest / 300, small * (0.1 + Strength / 100 * 0.46)), new Region(box))
                    : PhotoSteps.Blur(Math.Max(Longest / 300, small * (0.1 + Strength / 100 * 0.5)), new Region(box, Feather: small * 0.08));
            case PhotoTool.Arrow: return PhotoSteps.Shape(ShapeKind.Arrow, from, _to, Ink, PenWidth);
            case PhotoTool.Rectangle or PhotoTool.Ellipse:
                return PhotoSteps.Shape(_tool == PhotoTool.Rectangle ? ShapeKind.Rectangle : ShapeKind.Ellipse, from, _to, Ink, PenWidth, Filled ? Ink : null);
            default: return null;
        }
    }

    // Shift를 누르면 네모·원은 정사각형·정원으로, 화살표는 45도 단위로 맞춘다.
    private Point Straighten(Point from, Point to)
    {
        var d = to - from;
        if (_tool == PhotoTool.Arrow)
        {
            var angle = Math.Round(Math.Atan2(d.Y, d.X) / (Math.PI / 4)) * (Math.PI / 4);
            return from + new Vector(Math.Cos(angle), Math.Sin(angle)) * d.Length;
        }
        var side = Math.Max(Math.Abs(d.X), Math.Abs(d.Y));
        return from + new Vector(d.X < 0 ? -side : side, d.Y < 0 ? -side : side);
    }

    private (int X, int Y)? GripAt(Point at)
    {
        var reach = HandleSize * Scale;
        var near = Rect.Inflate(_box, reach, reach);
        if (!near.Contains(at)) return null;
        int Side(double value, double low, double high) =>
            Math.Abs(value - low) <= reach && Math.Abs(value - low) <= Math.Abs(value - high) ? -1 : Math.Abs(value - high) <= reach ? 1 : 0;
        var x = Side(at.X, _box.Left, _box.Right);
        var y = Side(at.Y, _box.Top, _box.Bottom);
        // 얹는 그림은 비율이 찌그러지지 않게 모서리로만 크기를 바꾼다.
        if (_tool == PhotoTool.Picture && (x == 0 || y == 0)) (x, y) = (0, 0);
        return (x, y);
    }

    private static Cursor CursorFor((int X, int Y)? grip) => grip switch
    {
        null => Cursors.Cross,
        (0, 0) => Cursors.SizeAll,
        (0, _) => Cursors.SizeNS,
        (_, 0) => Cursors.SizeWE,
        var (x, y) => x == y ? Cursors.SizeNWSE : Cursors.SizeNESW,
    };

    private void DragBox((int X, int Y) grip, Vector by)
    {
        if (grip is (0, 0))
        {
            var (x, y) = (_gripBox.X + by.X, _gripBox.Y + by.Y);
            if (_tool == PhotoTool.Crop) (x, y) = (Math.Clamp(x, 0, _photo.Width - _gripBox.Width), Math.Clamp(y, 0, _photo.Height - _gripBox.Height));
            _box = new Rect(x, y, _gripBox.Width, _gripBox.Height);
            BoxChanged?.Invoke();
            return;
        }
        var ratio = _tool == PhotoTool.Picture && Picture is { } picture ? picture.PixelWidth / (double)picture.PixelHeight : Ratio;
        // 움직이지 않는 쪽(잡은 곳의 반대쪽)을 기준으로 다시 잡는다.
        var anchor = new Point(grip.X < 0 ? _gripBox.Right : _gripBox.Left, grip.Y < 0 ? _gripBox.Bottom : _gripBox.Top);
        var moving = new Point((grip.X < 0 ? _gripBox.Left : _gripBox.Right) + (grip.X == 0 ? 0 : by.X), (grip.Y < 0 ? _gripBox.Top : _gripBox.Bottom) + (grip.Y == 0 ? 0 : by.Y));
        if (_tool == PhotoTool.Crop) moving = new Point(Math.Clamp(moving.X, 0, _photo.Width), Math.Clamp(moving.Y, 0, _photo.Height));
        var span = moving - anchor;
        if (ratio is { } r)
        {
            var width = grip.X == 0 ? Math.Abs(span.Y) * r : grip.Y == 0 ? Math.Abs(span.X) : Math.Max(Math.Abs(span.X), Math.Abs(span.Y) * r);
            double signX = span.X < 0 ? -1 : 1, signY = span.Y < 0 ? -1 : 1;
            if (_tool == PhotoTool.Crop)
            {
                width = Math.Min(width, signX < 0 ? anchor.X : _photo.Width - anchor.X);
                width = Math.Min(width, (signY < 0 ? anchor.Y : _photo.Height - anchor.Y) * r);
            }
            span = new Vector(signX * Math.Max(width, 1), signY * Math.Max(width, 1) / r);
        }
        _box = new Rect(anchor, anchor + span);
        BoxChanged?.Invoke();
    }

    private Point TextCorner(Point at)
    {
        // 커서가 글씨의 왼쪽 가운데에 오게 해서, 누른 자리에서 글씨가 시작되어 보이게 한다.
        var box = PhotoSteps.MeasureText(Words, new Point(0, 0), Look);
        return new Point(at.X, at.Y - box.Height / 2);
    }

    // ---- 그리기

    protected override HitTestResult? HitTestCore(PointHitTestParameters hit) => _tool == PhotoTool.None ? null : new PointHitTestResult(this, hit.HitPoint);

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth < 1) return;
        if (_preview is { } preview)
        {
            // 기울기를 미리 볼 때는 사진의 비율이 달라지므로, 찌그러지지 않게 안에 맞춰 넣는다.
            var fit = Math.Min(ActualWidth / preview.Width, ActualHeight / preview.Height);
            dc.DrawImage(preview, new Rect((ActualWidth - preview.Width * fit) / 2, (ActualHeight - preview.Height * fit) / 2, preview.Width * fit, preview.Height * fit));
        }
        if (_tool == PhotoTool.None) return;
        var accent = (Brush)FindResource("AccentBrush");
        var unit = Scale;
        dc.PushClip(new RectangleGeometry(new Rect(RenderSize)));
        dc.PushTransform(new ScaleTransform(1 / Fit, 1 / Fit));
        if (_tool is PhotoTool.Crop or PhotoTool.Picture) DrawBox(dc, accent, unit);
        else if (_tool == PhotoTool.Text && _hover is { } hover && Words.Trim().Length > 0)
        {
            dc.PushOpacity(0.75);
            PhotoSteps.DrawText(dc, Words, TextCorner(hover), Look);
            dc.Pop();
        }
        else if (_from is { } from)
        {
            switch (_tool)
            {
                case PhotoTool.Pen: PhotoSteps.DrawStroke(dc, _points, Ink, PenWidth); break;
                case PhotoTool.Arrow: PhotoSteps.DrawShape(dc, ShapeKind.Arrow, from, _to, Ink, PenWidth, null); break;
                case PhotoTool.Rectangle or PhotoTool.Ellipse:
                    PhotoSteps.DrawShape(dc, _tool == PhotoTool.Rectangle ? ShapeKind.Rectangle : ShapeKind.Ellipse, from, _to, Ink, PenWidth, Filled ? Ink : null);
                    break;
                default:
                    dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0x30, 255, 255, 255)), new Pen(accent, 1.5 * unit) { DashStyle = DashStyles.Dash }, new Rect(from, _to));
                    break;
            }
        }
        dc.Pop();
        dc.Pop();
    }

    private void DrawBox(DrawingContext dc, Brush accent, double unit)
    {
        if (_tool == PhotoTool.Crop)
        {
            var outside = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(_photo)), new RectangleGeometry(_box));
            dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(0x90, 0, 0, 0)), null, outside);
            var thirds = new Pen(new SolidColorBrush(Color.FromArgb(0x70, 255, 255, 255)), unit);
            for (var i = 1; i < 3; i++)
            {
                dc.DrawLine(thirds, new Point(_box.X + _box.Width * i / 3, _box.Top), new Point(_box.X + _box.Width * i / 3, _box.Bottom));
                dc.DrawLine(thirds, new Point(_box.Left, _box.Y + _box.Height * i / 3), new Point(_box.Right, _box.Y + _box.Height * i / 3));
            }
        }
        else if (Picture is { } picture)
        {
            dc.PushOpacity(PictureOpacity);
            dc.DrawImage(picture, _box);
            dc.Pop();
        }
        dc.DrawRectangle(null, new Pen(accent, 2 * unit), _box);
        for (var x = -1; x <= 1; x++)
            for (var y = -1; y <= 1; y++)
            {
                if ((x, y) == (0, 0) || (_tool == PhotoTool.Picture && (x == 0 || y == 0))) continue;
                var at = new Point(_box.X + _box.Width * (x + 1) / 2, _box.Y + _box.Height * (y + 1) / 2);
                dc.DrawEllipse(Brushes.White, new Pen(accent, 2 * unit), at, HandleSize / 2 * unit, HandleSize / 2 * unit);
            }
    }
}
