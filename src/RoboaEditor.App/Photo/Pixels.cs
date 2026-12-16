using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RoboaEditor.App.Photo;

/// <summary>사진 한 장의 픽셀(B, G, R, A 순서로 한 바이트씩, 투명도를 곱하지 않은 값). 고치는 일은 새것을 만들어 하고, 만들어진 것은 바꾸지 않는다.</summary>
internal sealed class Pixels(int width, int height, byte[] data, double dpiX = 96, double dpiY = 96)
{
    public int Width { get; } = width;
    public int Height { get; } = height;
    public byte[] Data { get; } = data;
    // 인쇄 크기와 화면에 보이는 크기가 편집 뒤에도 그대로이도록 원본의 값을 이어 간다.
    public double DpiX { get; } = dpiX;
    public double DpiY { get; } = dpiY;

    public Rect Bounds => new(0, 0, Width, Height);

    public Pixels(int width, int height, Pixels like) : this(width, height, new byte[checked(width * height * 4)], like.DpiX, like.DpiY) { }

    public Pixels Copy() => new(Width, Height, (byte[])Data.Clone(), DpiX, DpiY);

    public static Pixels From(BitmapSource image)
    {
        BitmapSource source = image.Format == PixelFormats.Bgra32 ? image : new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var data = new byte[checked(source.PixelWidth * source.PixelHeight * 4)];
        source.CopyPixels(data, source.PixelWidth * 4, 0);
        return new Pixels(source.PixelWidth, source.PixelHeight, data, image.DpiX, image.DpiY);
    }

    public BitmapSource ToBitmap()
    {
        var bitmap = BitmapSource.Create(Width, Height, DpiX, DpiY, PixelFormats.Bgra32, null, Data, Width * 4);
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>색에 투명도를 곱한 값. 이웃한 픽셀을 섞는 일은 이 값으로 해야 투명한 곳의 색이 번져 나오지 않는다.</summary>
    public byte[] Premultiplied()
    {
        var result = new byte[Data.Length];
        Parallel.For(0, Height, y =>
        {
            for (int i = y * Width * 4, end = i + Width * 4; i < end; i += 4)
            {
                var a = Data[i + 3];
                for (var c = 0; c < 3; c++) result[i + c] = (byte)((Data[i + c] * a + 127) / 255);
                result[i + 3] = a;
            }
        });
        return result;
    }

    /// <summary>투명도를 곱한 값 하나(0~255)를 곱하지 않은 값으로 되돌려 적는다.</summary>
    public static void Store(byte[] data, int i, double b, double g, double r, double a)
    {
        if (a < 0.5)
        {
            data[i] = data[i + 1] = data[i + 2] = data[i + 3] = 0;
            return;
        }
        var scale = 255 / a;
        data[i] = Byte(b * scale);
        data[i + 1] = Byte(g * scale);
        data[i + 2] = Byte(r * scale);
        data[i + 3] = Byte(a);
    }

    public static byte Byte(double value) => value <= 0 ? (byte)0 : value >= 255 ? (byte)255 : (byte)(value + 0.5);

    public bool HasTransparency()
    {
        for (var i = 3; i < Data.Length; i += 4)
            if (Data[i] < 250) return true;
        return false;
    }
}

/// <summary>고칠 범위. 네모나 타원이고, 가장자리를 feather 픽셀만큼 서서히 옅게 할 수 있다.</summary>
internal sealed record Region(Rect Bounds, bool Ellipse = false, double Feather = 0)
{
    /// <summary>이 픽셀에 고친 것을 얼마나 섞을지(0~1).</summary>
    public double Weight(int x, int y)
    {
        double px = x + 0.5, py = y + 0.5;
        if (Ellipse)
        {
            double rx = Bounds.Width / 2, ry = Bounds.Height / 2;
            var distance = Math.Sqrt(Math.Pow((px - Bounds.X - rx) / rx, 2) + Math.Pow((py - Bounds.Y - ry) / ry, 2));
            var depth = (1 - distance) * Math.Min(rx, ry);
            // 타원의 가장자리는 계단이 지지 않게 한 픽셀은 늘 부드럽게 한다.
            return Math.Clamp(Feather > 1 ? depth / Feather : depth + 0.5, 0, 1);
        }
        var inside = Math.Min(Math.Min(px - Bounds.Left, Bounds.Right - px), Math.Min(py - Bounds.Top, Bounds.Bottom - py));
        return inside <= 0 ? 0 : Feather > 0 ? Math.Min(1, inside / Feather) : 1;
    }

    public Int32Rect Clip(Pixels image)
    {
        var area = Rect.Intersect(Bounds, image.Bounds);
        if (area.IsEmpty) return Int32Rect.Empty;
        int left = (int)Math.Floor(area.Left), top = (int)Math.Floor(area.Top);
        return new Int32Rect(left, top, (int)Math.Ceiling(area.Right) - left, (int)Math.Ceiling(area.Bottom) - top);
    }
}
