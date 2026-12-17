using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RoboaEditor.App.Automation;

namespace RoboaEditor.App.Photo;

/// <summary>사진을 고치는 일 하나. Note는 무엇을 했는지 사람과 AI에게 알리는 말이고, Moves는 사진의 자리나 크기가 달라지는 일인지다.</summary>
internal sealed record PhotoStep(string Note, Func<Pixels, Pixels> Apply, bool Moves = false);

/// <summary>색 보정 값. 모두 -100~100이고 0이면 그대로다.</summary>
internal readonly record struct Tone(double Brightness = 0, double Contrast = 0, double Saturation = 0, double Temperature = 0, double Shadows = 0, double Highlights = 0)
{
    public bool IsNeutral => this == default;
}

internal enum ShapeKind { Rectangle, Ellipse, Line, Arrow }

/// <summary>글씨의 모양. Size는 글자 높이(픽셀)이고, Width가 있으면 그 너비에서 줄을 바꾼다.</summary>
internal sealed record TextLook(double Size, Color Color, string? Font = null, bool Bold = false, bool Italic = false, Color? Background = null,
    Color? Outline = null, double? Width = null, TextAlignment Align = TextAlignment.Left);

/// <summary>
/// 사진을 고치는 기능 한 벌. 사람이 쓰는 편집 패널과 AI 도구(PhotoTools)가 함께 쓴다. 자리와 길이는 모두 사진의 픽셀이다.
/// 글씨·도형은 WPF로 그리므로 PhotoEditor가 준비한 스레드에서 돈다.
/// </summary>
internal static partial class PhotoSteps
{
    // ---- 모양

    public static PhotoStep Crop(Rect area) => new("잘랐어요", image =>
    {
        int left = Math.Max(0, (int)Math.Round(area.Left)), top = Math.Max(0, (int)Math.Round(area.Top));
        // 너비와 높이를 따로 맞춰야 1:1처럼 비율을 정해 자른 것이 1픽셀 어긋나지 않는다. 왼쪽이나 위로 넘친 만큼은 뺀다.
        int width = Math.Min(image.Width - left, (int)Math.Round(area.Width + Math.Min(0, area.Left))), height = Math.Min(image.Height - top, (int)Math.Round(area.Height + Math.Min(0, area.Top)));
        if (width < 1 || height < 1) throw new EditException($"자를 범위가 사진({image.Width}×{image.Height}) 밖이에요");
        return Cut(image, left, top, width, height);
    }, true);

    public static PhotoStep Flip(bool horizontal) => new(horizontal ? "좌우로 뒤집었어요" : "위아래로 뒤집었어요", image =>
        Remap(image, image.Width, image.Height, (x, y) => horizontal ? (image.Width - 1 - x, y) : (x, image.Height - 1 - y)), true);

    /// <summary>시계 방향으로 돌린다. 90도 단위가 아니면 빈 모서리가 생기는데, keepAll이면 사진을 자르지 않고 모서리를 투명하게 남기고, 아니면 원래 비율대로 빈 곳 없는 안쪽만 남긴다.</summary>
    public static PhotoStep Rotate(double degrees, bool keepAll = false) => new($"{degrees:0.#}도 돌렸어요", image =>
    {
        int w = image.Width, h = image.Height;
        var turn = ((degrees % 360) + 360) % 360;
        if (turn == 0) return image;
        if (turn == 90) return Remap(image, h, w, (x, y) => (y, h - 1 - x));
        if (turn == 180) return Remap(image, w, h, (x, y) => (w - 1 - x, h - 1 - y));
        if (turn == 270) return Remap(image, h, w, (x, y) => (w - 1 - y, x));
        var radians = turn * Math.PI / 180;
        double cos = Math.Cos(radians), sin = Math.Sin(radians);
        var (width, height) = keepAll
            ? (w * Math.Abs(cos) + h * Math.Abs(sin), w * Math.Abs(sin) + h * Math.Abs(cos))
            : InnerSize(w, h, Math.Abs(sin), Math.Abs(cos));
        int outWidth = Math.Max(1, (int)Math.Floor(width + 1e-6)), outHeight = Math.Max(1, (int)Math.Floor(height + 1e-6));
        CheckSize(outWidth, outHeight);
        var source = image.Premultiplied();
        var result = new Pixels(outWidth, outHeight, image);
        Parallel.For(0, outHeight, y =>
        {
            for (var x = 0; x < outWidth; x++)
            {
                double dx = x + 0.5 - outWidth / 2.0, dy = y + 0.5 - outHeight / 2.0;
                Sample(source, w, h, dx * cos + dy * sin + w / 2.0 - 0.5, -dx * sin + dy * cos + h / 2.0 - 0.5, result.Data, (y * outWidth + x) * 4);
            }
        });
        return result;
    }, true);

    /// <summary>크기를 바꾼다. 한쪽만 주면 비율을 지킨다.</summary>
    public static PhotoStep Resize(double? width, double? height) => new("크기를 바꿨어요", image =>
    {
        if (width is null && height is null) throw new EditException("바꿀 너비나 높이가 필요해요");
        var w = (int)Math.Round(width ?? height!.Value * image.Width / image.Height);
        var h = (int)Math.Round(height ?? width!.Value * image.Height / image.Width);
        return Resample(image, Math.Max(1, w), Math.Max(1, h));
    }, true);

    // ---- 색

    public static PhotoStep Adjust(Tone tone, Region? region = null) => new("색을 보정했어요", image =>
    {
        var curves = new byte[3][];
        for (var c = 0; c < 3; c++)
        {
            // 0은 파랑, 2는 빨강이다. 색온도를 올리면 빨강이 늘고 파랑이 줄어 따뜻해진다.
            var warm = c == 2 ? 1 + tone.Temperature * 0.0025 : c == 0 ? 1 - tone.Temperature * 0.0025 : 1;
            var slope = tone.Contrast >= 0 ? 1 + tone.Contrast * 0.015 : 1 + tone.Contrast * 0.0085;
            curves[c] = Enumerable.Range(0, 256).Select(i =>
            {
                var v = i / 255.0 * warm;
                v += tone.Brightness * 0.0025 * (1 + Math.Sin(Math.PI * Math.Clamp(v, 0, 1)));
                v = (v - 0.5) * slope + 0.5;
                return Pixels.Byte(v * 255);
            }).ToArray();
        }
        var saturation = tone.Saturation >= 0 ? 1 + tone.Saturation * 0.01 : 1 + tone.Saturation * 0.01;
        double shadows = tone.Shadows * 0.45, highlights = tone.Highlights * 0.45;
        return Recolor(image, region, (ref double b, ref double g, ref double r) =>
        {
            b = curves[0][(int)b];
            g = curves[1][(int)g];
            r = curves[2][(int)r];
            var luma = Luma(b, g, r);
            if (shadows != 0 || highlights != 0)
            {
                // 어두운 곳과 밝은 곳만 따로 올리고 내린다. 아주 검은 점과 흰 점은 거의 움직이지 않는다.
                var t = Math.Clamp(luma / 255, 0, 1);
                var shift = shadows * 6.75 * t * (1 - t) * (1 - t) + highlights * 6.75 * t * t * (1 - t);
                b += shift;
                g += shift;
                r += shift;
                luma += shift;
            }
            if (saturation != 1)
            {
                b = luma + (b - luma) * saturation;
                g = luma + (g - luma) * saturation;
                r = luma + (r - luma) * saturation;
            }
        });
    });

    public static PhotoStep Grayscale(Region? region = null) => new("흑백으로 바꿨어요", image =>
        Recolor(image, region, (ref double b, ref double g, ref double r) => b = g = r = Luma(b, g, r)));

    public static PhotoStep Sepia(Region? region = null) => new("세피아 색으로 바꿨어요", image =>
        Recolor(image, region, (ref double b, ref double g, ref double r) =>
        {
            double blue = b, green = g, red = r;
            r = red * 0.393 + green * 0.769 + blue * 0.189;
            g = red * 0.349 + green * 0.686 + blue * 0.168;
            b = red * 0.272 + green * 0.534 + blue * 0.131;
        }));

    public static PhotoStep Invert(Region? region = null) => new("색을 뒤집었어요", image =>
        Recolor(image, region, (ref double b, ref double g, ref double r) => (b, g, r) = (255 - b, 255 - g, 255 - r)));

    /// <summary>가장 어두운 곳과 밝은 곳(양쪽 0.5%는 빼고)이 검정과 흰색에 닿도록 밝기를 펴고, 전체가 어둡거나 밝으면 가운데로 당긴다.</summary>
    public static PhotoStep AutoLevels() => new("자동으로 보정했어요", image =>
    {
        var histogram = new long[256];
        long count = 0;
        for (var i = 0; i < image.Data.Length; i += 4)
        {
            if (image.Data[i + 3] < 8) continue;
            histogram[(int)Luma(image.Data[i], image.Data[i + 1], image.Data[i + 2])]++;
            count++;
        }
        if (count == 0) return image;
        int low = 0, high = 255;
        for (long seen = histogram[0]; low < 255 && seen < count * 0.005; seen += histogram[low]) low++;
        for (long seen = histogram[255]; high > 0 && seen < count * 0.005; seen += histogram[high]) high--;
        if (high - low < 10) return image;
        // 좁은 범위를 끝까지 펴면 거칠어지므로 펴는 정도를 묶어 둔다.
        low = Math.Min(low, 70);
        high = Math.Max(high, 170);
        double Spread(int v) => Math.Clamp((v - low) / (double)(high - low), 0, 1);
        var mean = Math.Clamp(Enumerable.Range(0, 256).Sum(v => histogram[v] * Spread(v)) / count, 0.05, 0.95);
        var gamma = Math.Clamp(Math.Log(0.5) / Math.Log(mean), 0.75, 1.3);
        var curve = Enumerable.Range(0, 256).Select(v => Pixels.Byte(255 * Math.Pow(Spread(v), gamma))).ToArray();
        return Recolor(image, null, (ref double b, ref double g, ref double r) => (b, g, r) = (curve[(int)b], curve[(int)g], curve[(int)r]));
    });

    // ---- 흐리게·선명하게·가리기

    public static PhotoStep Blur(double radius, Region? region = null) => new("흐리게 했어요", image =>
        Mix(image, region, (int)Math.Ceiling(radius * 2), part => Gaussian(part, radius / 2)));

    public static PhotoStep Sharpen(double amount, Region? region = null) => new("선명하게 했어요", image =>
    {
        var sigma = Math.Clamp(Math.Max(image.Width, image.Height) / 2000.0, 0.8, 3);
        return Mix(image, region, (int)Math.Ceiling(sigma * 4), part =>
        {
            var soft = Gaussian(part, sigma);
            var result = new Pixels(part.Width, part.Height, part);
            Parallel.For(0, part.Height, y =>
            {
                for (int i = y * part.Width * 4, end = i + part.Width * 4; i < end; i += 4)
                {
                    for (var c = 0; c < 3; c++) result.Data[i + c] = Pixels.Byte(part.Data[i + c] + (part.Data[i + c] - soft.Data[i + c]) * amount * 0.02);
                    result.Data[i + 3] = part.Data[i + 3];
                }
            });
            return result;
        });
    });

    /// <summary>모자이크. block은 네모 한 칸의 크기다.</summary>
    public static PhotoStep Pixelate(double block, Region? region = null) => new("모자이크했어요", image =>
    {
        var size = Math.Max(2, (int)Math.Round(block));
        return Mix(image, region, 0, part => Mosaic(part, size));
    });

    /// <summary>범위를 한 색으로 칠한다.</summary>
    public static PhotoStep Fill(Region region, Color color) => new("칠했어요", image => Mix(image, region, 0, part =>
    {
        var result = new Pixels(part.Width, part.Height, part);
        var share = color.A / 255.0;
        for (var i = 0; i < result.Data.Length; i += 4)
        {
            var under = part.Data[i + 3] / 255.0 * (1 - share);
            Pixels.Store(result.Data, i, color.B * share + part.Data[i] * under, color.G * share + part.Data[i + 1] * under,
                color.R * share + part.Data[i + 2] * under, color.A + 255 * under);
        }
        return result;
    }));

    public static PhotoStep Erase(Region region) => new("투명하게 지웠어요", image => Mix(image, region, 0, part => new Pixels(part.Width, part.Height, part)));

    public static PhotoStep RemoveBackground(int level) => new("배경을 지웠어요", image =>
    {
        var cleared = Pixels.From(StampImaging.RemoveBackground(image.ToBitmap(), level));
        return new Pixels(cleared.Width, cleared.Height, cleared.Data, image.DpiX, image.DpiY);
    });

    // ---- 얹기

    public static PhotoStep Text(string text, Point at, TextLook look) => new($"글씨를 넣었어요: {text.ReplaceLineEndings(" ")}", image =>
    {
        var box = MeasureText(text, at, look);
        var edge = look.Size * 0.12;
        return Paint(image, Rect.Inflate(box, edge, edge), dc => DrawText(dc, text, at, look));
    });

    public static PhotoStep Shape(ShapeKind kind, Point from, Point to, Color color, double thickness, Color? fill = null) => new(kind switch
    {
        ShapeKind.Rectangle => "네모를 그렸어요",
        ShapeKind.Ellipse => "원을 그렸어요",
        ShapeKind.Line => "선을 그렸어요",
        _ => "화살표를 그렸어요",
    }, image => Paint(image, Rect.Inflate(new Rect(from, to), thickness * 3, thickness * 3), dc => DrawShape(dc, kind, from, to, color, thickness, fill)));

    public static PhotoStep Stroke(IReadOnlyList<Point> points, Color color, double thickness) => new("펜으로 그렸어요", image =>
    {
        if (points.Count == 0) throw new EditException("그릴 점이 없어요");
        var box = new Rect(points[0], points[0]);
        foreach (var point in points) box.Union(point);
        return Paint(image, Rect.Inflate(box, thickness, thickness), dc => DrawStroke(dc, points, color, thickness));
    });

    /// <summary>다른 그림을 얹는다. 너비나 높이 하나만 주면 비율을 지키고, 둘 다 없으면 제 크기로 얹는다.</summary>
    public static PhotoStep Overlay(BitmapSource picture, string name, Point at, double? width, double? height, double opacity, double rotation) =>
        new($"{name} 그림을 얹었어요", image =>
        {
            var w = width ?? (height is { } tall ? tall * picture.PixelWidth / picture.PixelHeight : picture.PixelWidth);
            var h = height ?? w * picture.PixelHeight / picture.PixelWidth;
            if (w < 1 || h < 1) throw new EditException("얹을 그림의 크기가 너무 작아요");
            var sized = Resample(Pixels.From(picture), Math.Max(1, (int)Math.Round(w)), Math.Max(1, (int)Math.Round(h))).ToBitmap();
            var box = new Rect(at.X, at.Y, w, h);
            var turn = new RotateTransform(rotation, at.X + w / 2, at.Y + h / 2);
            return Paint(image, turn.TransformBounds(box), dc =>
            {
                dc.PushTransform(turn);
                dc.PushOpacity(Math.Clamp(opacity, 0, 1));
                dc.DrawImage(sized, box);
            });
        });

    // ---- 그리기. 편집 패널이 놓기 전에 미리 보일 때도 같은 것을 쓴다.

    /// <summary>글씨가 차지할 자리.</summary>
    public static Rect MeasureText(string text, Point at, TextLook look) => Layout(text, at, look).Box;

    public static void DrawText(DrawingContext dc, string text, Point at, TextLook look)
    {
        var (formatted, box) = Layout(text, at, look);
        if (look.Background is { } back) dc.DrawRoundedRectangle(Solid(back), null, box, look.Size * 0.18, look.Size * 0.18);
        var origin = look.Background is null ? box.TopLeft : new Point(box.X + look.Size * 0.3, box.Y + look.Size * 0.15);
        if (look.Outline is { } outline)
            dc.DrawGeometry(null, new Pen(Solid(outline), look.Size * 0.12) { LineJoin = PenLineJoin.Round }, formatted.BuildGeometry(origin));
        dc.DrawText(formatted, origin);
    }

    public static void DrawShape(DrawingContext dc, ShapeKind kind, Point from, Point to, Color color, double thickness, Color? fill)
    {
        var pen = RoundPen(color, thickness);
        var box = new Rect(from, to);
        var inside = fill is { } tint ? Solid(tint) : null;
        switch (kind)
        {
            case ShapeKind.Rectangle:
                dc.DrawRectangle(inside, pen, box);
                break;
            case ShapeKind.Ellipse:
                dc.DrawEllipse(inside, pen, new Point(box.X + box.Width / 2, box.Y + box.Height / 2), box.Width / 2, box.Height / 2);
                break;
            case ShapeKind.Line:
                dc.DrawLine(pen, from, to);
                break;
            default:
                var along = to - from;
                if (along.Length < 0.5) return;
                var length = along.Length;
                along.Normalize();
                var head = Math.Min(length, thickness * 4.2);
                var side = new Vector(-along.Y, along.X) * head * 0.5;
                var neck = to - along * head;
                // 선은 머리 안쪽에서 끝내 뾰족한 끝을 가리지 않게 한다.
                if (length > head) dc.DrawLine(new Pen(pen.Brush, thickness) { StartLineCap = PenLineCap.Round }, from, neck + along * head * 0.2);
                var tip = new StreamGeometry();
                using (var path = tip.Open())
                {
                    path.BeginFigure(to, true, true);
                    path.LineTo(neck + side, true, true);
                    path.LineTo(neck - side, true, true);
                }
                dc.DrawGeometry(pen.Brush, null, tip);
                break;
        }
    }

    public static void DrawStroke(DrawingContext dc, IReadOnlyList<Point> points, Color color, double thickness)
    {
        var pen = RoundPen(color, thickness);
        if (points.Count == 1)
        {
            dc.DrawEllipse(pen.Brush, null, points[0], thickness / 2, thickness / 2);
            return;
        }
        var line = new StreamGeometry();
        using (var path = line.Open())
        {
            path.BeginFigure(points[0], false, false);
            path.PolyLineTo([.. points.Skip(1)], true, true);
        }
        dc.DrawGeometry(null, pen, line);
    }

    private static Pen RoundPen(Color color, double thickness) =>
        new(Solid(color), thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };

    private static SolidColorBrush Solid(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static (FormattedText Text, Rect Box) Layout(string text, Point at, TextLook look)
    {
        var family = new FontFamily(string.IsNullOrWhiteSpace(look.Font) ? "Malgun Gothic" : $"{look.Font}, Malgun Gothic");
        var face = new Typeface(family, look.Italic ? FontStyles.Italic : FontStyles.Normal, look.Bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal);
        var formatted = new FormattedText(text, CultureInfo.GetCultureInfo("ko-KR"), FlowDirection.LeftToRight, face, Math.Max(1, look.Size), Solid(look.Color), 1)
        {
            TextAlignment = look.Align,
        };
        var pad = look.Background is null ? 0 : look.Size * 0.3;
        // 정렬하려면 너비가 있어야 하므로, 정하지 않았으면 가장 긴 줄의 너비로 맞춘다.
        formatted.MaxTextWidth = Math.Max(1, look.Width is { } width ? width - 2 * pad : Math.Ceiling(formatted.WidthIncludingTrailingWhitespace) + 1);
        return (formatted, new Rect(at.X, at.Y, formatted.MaxTextWidth + 2 * pad, formatted.Height + pad));
    }
}
