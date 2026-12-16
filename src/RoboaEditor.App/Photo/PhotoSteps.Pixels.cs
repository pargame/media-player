using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RoboaEditor.App.Automation;

namespace RoboaEditor.App.Photo;

// 픽셀을 하나씩 다루는 바탕 기능. 줄 단위로 나눠 여러 코어에서 함께 돈다.
internal static partial class PhotoSteps
{
    public const int MaxSide = 20_000;
    private const long MaxPixels = 120_000_000;

    private delegate void ColorChange(ref double b, ref double g, ref double r);

    public static void CheckSize(long width, long height)
    {
        if (width > MaxSide || height > MaxSide || width * height > MaxPixels)
            throw new EditException($"{width}×{height}는 너무 커요. 한 변 {MaxSide:N0}픽셀, 모두 {MaxPixels / 1_000_000}백만 픽셀까지 돼요");
    }

    private static EditException Outside(Pixels image) => new($"고칠 범위가 사진({image.Width}×{image.Height}) 밖이에요");

    private static double Luma(double b, double g, double r) => b * 0.114 + g * 0.587 + r * 0.299;

    private static Pixels Cut(Pixels image, int left, int top, int width, int height)
    {
        var part = new Pixels(width, height, image);
        for (var y = 0; y < height; y++) Buffer.BlockCopy(image.Data, ((top + y) * image.Width + left) * 4, part.Data, y * width * 4, width * 4);
        return part;
    }

    /// <summary>WPF로 그린 것을 사진 위에 얹는다. 그리는 범위만큼만 그림을 만들어 큰 사진에서도 빠르다.</summary>
    private static Pixels Paint(Pixels image, Rect bounds, Action<DrawingContext> draw)
    {
        var area = new Region(bounds).Clip(image);
        if (area.IsEmpty || area.Width < 1 || area.Height < 1) throw new EditException($"그릴 자리가 사진({image.Width}×{image.Height}) 밖이에요");
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new TranslateTransform(-area.X, -area.Y));
            draw(dc);
        }
        var target = new RenderTargetBitmap(area.Width, area.Height, 96, 96, PixelFormats.Pbgra32);
        target.Render(visual);
        var layer = new byte[area.Width * area.Height * 4];
        target.CopyPixels(layer, area.Width * 4, 0);
        var result = image.Copy();
        Parallel.For(0, area.Height, y =>
        {
            for (var x = 0; x < area.Width; x++)
            {
                int s = (y * area.Width + x) * 4, d = ((area.Y + y) * image.Width + area.X + x) * 4;
                if (layer[s + 3] == 0) continue;
                var under = result.Data[d + 3] / 255.0 * (1 - layer[s + 3] / 255.0);
                Pixels.Store(result.Data, d, layer[s] + result.Data[d] * under, layer[s + 1] + result.Data[d + 1] * under,
                    layer[s + 2] + result.Data[d + 2] * under, layer[s + 3] + 255 * under);
            }
        });
        return result;
    }

    private static Pixels Recolor(Pixels image, Region? region, ColorChange change)
    {
        var area = region?.Clip(image) ?? new Int32Rect(0, 0, image.Width, image.Height);
        if (area.IsEmpty) throw Outside(image);
        var result = image.Copy();
        Parallel.For(area.Y, area.Y + area.Height, y =>
        {
            for (var x = area.X; x < area.X + area.Width; x++)
            {
                var i = (y * image.Width + x) * 4;
                double b = image.Data[i], g = image.Data[i + 1], r = image.Data[i + 2];
                change(ref b, ref g, ref r);
                var weight = region?.Weight(x, y) ?? 1;
                result.Data[i] = Pixels.Byte(image.Data[i] + (b - image.Data[i]) * weight);
                result.Data[i + 1] = Pixels.Byte(image.Data[i + 1] + (g - image.Data[i + 1]) * weight);
                result.Data[i + 2] = Pixels.Byte(image.Data[i + 2] + (r - image.Data[i + 2]) * weight);
            }
        });
        return result;
    }

    /// <summary>범위(와 둘레 margin)만 떼어 내 고친 뒤 범위의 모양대로 섞어 넣는다. 범위가 없으면 사진 전체를 고친다.</summary>
    private static Pixels Mix(Pixels image, Region? region, int margin, Func<Pixels, Pixels> change)
    {
        if (region is null) return change(image);
        var area = region.Clip(image);
        if (area.IsEmpty) throw Outside(image);
        int left = Math.Max(0, area.X - margin), top = Math.Max(0, area.Y - margin);
        int width = Math.Min(image.Width, area.X + area.Width + margin) - left, height = Math.Min(image.Height, area.Y + area.Height + margin) - top;
        var changed = change(Cut(image, left, top, width, height));
        var result = image.Copy();
        Parallel.For(area.Y, area.Y + area.Height, y =>
        {
            for (var x = area.X; x < area.X + area.Width; x++)
            {
                var weight = region.Weight(x, y);
                if (weight <= 0) continue;
                int s = ((y - top) * width + x - left) * 4, d = (y * image.Width + x) * 4;
                double from = image.Data[d + 3] / 255.0 * (1 - weight), to = changed.Data[s + 3] / 255.0 * weight;
                Pixels.Store(result.Data, d, image.Data[d] * from + changed.Data[s] * to, image.Data[d + 1] * from + changed.Data[s + 1] * to,
                    image.Data[d + 2] * from + changed.Data[s + 2] * to, (from + to) * 255);
            }
        });
        return result;
    }

    private static Pixels Remap(Pixels image, int width, int height, Func<int, int, (int X, int Y)> from)
    {
        var result = new Pixels(width, height, image);
        Parallel.For(0, height, y =>
        {
            for (var x = 0; x < width; x++)
            {
                var (sx, sy) = from(x, y);
                int s = (sy * image.Width + sx) * 4, d = (y * width + x) * 4;
                for (var c = 0; c < 4; c++) result.Data[d + c] = image.Data[s + c];
            }
        });
        return result;
    }

    private static Pixels Mosaic(Pixels image, int size)
    {
        var source = image.Premultiplied();
        var result = new Pixels(image.Width, image.Height, image);
        Parallel.For(0, (image.Height + size - 1) / size, row =>
        {
            for (var left = 0; left < image.Width; left += size)
            {
                int top = row * size, right = Math.Min(image.Width, left + size), bottom = Math.Min(image.Height, top + size);
                long b = 0, g = 0, r = 0, a = 0;
                for (var y = top; y < bottom; y++)
                    for (var x = left; x < right; x++)
                    {
                        var i = (y * image.Width + x) * 4;
                        b += source[i];
                        g += source[i + 1];
                        r += source[i + 2];
                        a += source[i + 3];
                    }
                double count = (right - left) * (bottom - top);
                for (var y = top; y < bottom; y++)
                    for (var x = left; x < right; x++)
                        Pixels.Store(result.Data, (y * image.Width + x) * 4, b / count, g / count, r / count, a / count);
            }
        });
        return result;
    }

    // 네 이웃을 거리대로 섞는다. 사진 밖은 투명한 것으로 본다.
    private static void Sample(byte[] source, int width, int height, double x, double y, byte[] target, int t)
    {
        int left = (int)Math.Floor(x), top = (int)Math.Floor(y);
        double fx = x - left, fy = y - top, b = 0, g = 0, r = 0, a = 0;
        for (var dy = 0; dy < 2; dy++)
            for (var dx = 0; dx < 2; dx++)
            {
                int sx = left + dx, sy = top + dy;
                if (sx < 0 || sy < 0 || sx >= width || sy >= height) continue;
                var weight = (dx == 0 ? 1 - fx : fx) * (dy == 0 ? 1 - fy : fy);
                var i = (sy * width + sx) * 4;
                b += source[i] * weight;
                g += source[i + 1] * weight;
                r += source[i + 2] * weight;
                a += source[i + 3] * weight;
            }
        Pixels.Store(target, t, b, g, r, a);
    }

    /// <summary>돌린 사진 안에 빈 곳 없이 들어가는 가장 큰 네모의 크기.</summary>
    private static (double Width, double Height) InnerSize(double w, double h, double sin, double cos)
    {
        double longer = Math.Max(w, h), shorter = Math.Min(w, h);
        if (shorter <= 2 * sin * cos * longer || Math.Abs(sin - cos) < 1e-10)
        {
            var half = shorter / 2;
            return w >= h ? (half / sin, half / cos) : (half / cos, half / sin);
        }
        var twice = cos * cos - sin * sin;
        return ((w * cos - h * sin) / twice, (h * cos - w * sin) / twice);
    }

    /// <summary>크기를 바꾼다(Catmull-Rom). 줄일 때는 줄어드는 만큼 넓게 모아 섞어 가는 줄이 깨지지 않는다.</summary>
    public static Pixels Resample(Pixels image, int width, int height)
    {
        CheckSize(width, height);
        if (width == image.Width && height == image.Height) return image;
        var source = image.Premultiplied();
        var across = Weights(image.Width, width);
        var middle = new ushort[checked(width * image.Height * 4)];
        Parallel.For(0, image.Height, y =>
        {
            for (var x = 0; x < width; x++)
            {
                var (start, weights) = across[x];
                double b = 0, g = 0, r = 0, a = 0;
                for (var k = 0; k < weights.Length; k++)
                {
                    var i = (y * image.Width + start + k) * 4;
                    b += source[i] * weights[k];
                    g += source[i + 1] * weights[k];
                    r += source[i + 2] * weights[k];
                    a += source[i + 3] * weights[k];
                }
                var m = (y * width + x) * 4;
                middle[m] = Wide(b);
                middle[m + 1] = Wide(g);
                middle[m + 2] = Wide(r);
                middle[m + 3] = Wide(a);
            }
        });
        var down = Weights(image.Height, height);
        var result = new Pixels(width, height, image);
        Parallel.For(0, height, y =>
        {
            var (start, weights) = down[y];
            for (var x = 0; x < width; x++)
            {
                double b = 0, g = 0, r = 0, a = 0;
                for (var k = 0; k < weights.Length; k++)
                {
                    var i = ((start + k) * width + x) * 4;
                    b += middle[i] * weights[k];
                    g += middle[i + 1] * weights[k];
                    r += middle[i + 2] * weights[k];
                    a += middle[i + 3] * weights[k];
                }
                Pixels.Store(result.Data, (y * width + x) * 4, b / 256, g / 256, r / 256, Math.Min(255, a / 256));
            }
        });
        return result;

        static ushort Wide(double value) => (ushort)Math.Clamp(value * 256 + 0.5, 0, 65280);
    }

    private static (int Start, double[] Weights)[] Weights(int from, int to)
    {
        var ratio = from / (double)to;
        var stretch = Math.Max(1, ratio);
        return Enumerable.Range(0, to).Select(i =>
        {
            var center = (i + 0.5) * ratio - 0.5;
            int start = Math.Max(0, (int)Math.Ceiling(center - 2 * stretch)), end = Math.Min(from - 1, (int)Math.Floor(center + 2 * stretch));
            var weights = new double[end - start + 1];
            for (var k = 0; k < weights.Length; k++) weights[k] = Cubic((start + k - center) / stretch);
            var total = weights.Sum();
            for (var k = 0; k < weights.Length; k++) weights[k] /= total;
            return (start, weights);
        }).ToArray();

        static double Cubic(double x)
        {
            x = Math.Abs(x);
            return x < 1 ? (1.5 * x - 2.5) * x * x + 1 : x < 2 ? ((-0.5 * x + 2.5) * x - 4) * x + 2 : 0;
        }
    }

    /// <summary>가우스 흐림. 상자 흐림을 세 번 겹친 것과 거의 같아서, 세기가 커도 걸리는 시간이 같다.</summary>
    private static Pixels Gaussian(Pixels image, double sigma)
    {
        if (sigma < 0.3) return image;
        var current = image.Premultiplied();
        var next = new byte[current.Length];
        // 세 번의 상자 너비를 합쳐 원하는 세기가 되게 나눈다.
        var small = (int)Math.Floor(Math.Sqrt(12 * sigma * sigma / 3 + 1));
        if (small % 2 == 0) small--;
        var count = (int)Math.Round((12 * sigma * sigma - 3 * small * small - 12 * small - 9) / (-4.0 * small - 4));
        for (var pass = 0; pass < 3; pass++)
        {
            var half = ((pass < count ? small : small + 2) - 1) / 2;
            if (half < 1) continue;
            Box(current, next, image.Width, image.Height, half, 4, image.Width * 4);
            Box(next, current, image.Height, image.Width, half, image.Width * 4, 4);
        }
        var result = new Pixels(image.Width, image.Height, image);
        Parallel.For(0, image.Height, y =>
        {
            for (int i = y * image.Width * 4, end = i + image.Width * 4; i < end; i += 4)
                Pixels.Store(result.Data, i, current[i], current[i + 1], current[i + 2], current[i + 3]);
        });
        return result;
    }

    // 한 방향으로 이웃 half개씩을 고르게 섞는다. 사진 끝에서는 끝 픽셀이 이어지는 것으로 본다.
    private static void Box(byte[] source, byte[] target, int length, int lines, int half, int step, int lineStep) => Parallel.For(0, lines, line =>
    {
        var size = 2 * half + 1;
        for (var c = 0; c < 4; c++)
        {
            var origin = line * lineStep + c;
            long sum = 0;
            for (var k = -half; k <= half; k++) sum += source[origin + Math.Clamp(k, 0, length - 1) * step];
            for (var i = 0; i < length; i++)
            {
                target[origin + i * step] = (byte)((sum + half) / size);
                sum += source[origin + Math.Min(length - 1, i + half + 1) * step] - source[origin + Math.Max(0, i - half) * step];
            }
        }
    });
}
