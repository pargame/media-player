using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MediaPlayer.App;

/// <summary>도장·로고로 쓸 그림 한 장. 흰 바탕을 지운 그림은 처음 쓸 때 한 번만 만든다.</summary>
internal sealed class StampImage(string path, BitmapSource original)
{
    private BitmapSource? _clean;

    public string Path { get; } = path;
    public BitmapSource Original { get; } = original;

    public BitmapSource Get(bool removeWhite) => removeWhite ? _clean ??= StampImaging.RemoveWhite(Original) : Original;
}

/// <summary>
/// 쪽 위에 놓은 도장. 위치와 너비는 쪽 크기에 대한 비율(0~1)이라 화면 배율이나 저장 해상도와 상관없이 같은 자리에 찍힌다.
/// </summary>
internal sealed class PlacedStamp(StampImage image)
{
    public StampImage Image { get; } = image;

    /// <summary>찍을 쪽(0부터). AllPages면 모든 쪽의 같은 자리에 찍는다.</summary>
    public int Page { get; set; }
    public bool AllPages { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; }
    public double Rotation { get; set; }
    public double Opacity { get; set; } = 1;
    public bool RemoveWhite { get; set; }

    public BitmapSource Source => Image.Get(RemoveWhite);

    public bool IsOn(int page) => AllPages || Page == page;

    /// <summary>쪽 크기(pageWidth × pageHeight)에서 도장이 차지하는 사각형. 높이는 그림 비율을 따른다.</summary>
    public Rect Bounds(double pageWidth, double pageHeight)
    {
        var source = Image.Original;
        var width = Width * pageWidth;
        var height = width * source.PixelHeight / Math.Max(1, source.PixelWidth);
        return new Rect(X * pageWidth, Y * pageHeight, width, height);
    }
}

/// <summary>
/// 자주 쓰는 도장·로고 그림을 모아 두는 곳. 사용자 로컬 앱 데이터 폴더에 복사해 두어서 원본을 옮기거나 지워도 남는다.
/// </summary>
internal static class StampLibrary
{
    public static string Folder { get; } = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        System.IO.Path.GetFileNameWithoutExtension(Environment.ProcessPath ?? "Viewer"), "Stamps");

    public static IReadOnlyList<string> Files() =>
        Directory.Exists(Folder)
            ? Directory.EnumerateFiles(Folder).OrderBy(File.GetCreationTimeUtc).ToList()
            : [];

    public static string Add(string source)
    {
        Directory.CreateDirectory(Folder);
        var target = ImageFiles.UniquePath(System.IO.Path.Combine(Folder, System.IO.Path.GetFileName(source)));
        File.Copy(source, target);
        File.SetCreationTimeUtc(target, DateTime.UtcNow);
        return target;
    }

    public static void Remove(string path)
    {
        if (System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path)) is { } folder &&
            string.Equals(folder.TrimEnd('\\'), Folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            File.Delete(path);
    }
}

internal static class StampImaging
{
    /// <summary>
    /// 흰 종이에 찍어 스캔한 도장처럼 바탕이 흰 그림에서 흰색을 투명하게 바꾼다. 색마다 흰색에서 떨어진 만큼만 남겨서(color to alpha)
    /// 번진 가장자리도 자연스럽고, 종이 얼룩 정도의 옅은 색은 지운다.
    /// </summary>
    public static BitmapSource RemoveWhite(BitmapSource source)
    {
        var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var width = converted.PixelWidth;
        var height = converted.PixelHeight;
        var stride = width * 4;
        var pixels = new byte[stride * height];
        converted.CopyPixels(pixels, stride, 0);
        for (var i = 0; i < pixels.Length; i += 4)
        {
            int b = pixels[i], g = pixels[i + 1], r = pixels[i + 2];
            var distance = Math.Max(255 - r, Math.Max(255 - g, 255 - b)) / 255.0;
            if (distance < 0.08)
            {
                pixels[i + 3] = 0;
                continue;
            }
            pixels[i] = Unmix(b, distance);
            pixels[i + 1] = Unmix(g, distance);
            pixels[i + 2] = Unmix(r, distance);
            pixels[i + 3] = (byte)Math.Round(pixels[i + 3] * distance);
        }
        var result = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        result.Freeze();
        return result;
    }

    // 흰색과 섞이기 전의 색: c = 255 - (255 - c') / a
    private static byte Unmix(int value, double alpha) => (byte)Math.Clamp(Math.Round(255 - (255 - value) / alpha), 0, 255);

    /// <summary>쪽 그림 위에 도장을 찍은 새 그림을 만든다. WPF 그리기를 쓰므로 UI 스레드에서 불러야 한다.</summary>
    public static BitmapSource Compose(BitmapSource page, IEnumerable<PlacedStamp> stamps)
    {
        double width = page.PixelWidth, height = page.PixelHeight;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawImage(page, new Rect(0, 0, width, height));
            foreach (var stamp in stamps)
            {
                var bounds = stamp.Bounds(width, height);
                var center = new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
                dc.PushTransform(new RotateTransform(stamp.Rotation, center.X, center.Y));
                dc.PushOpacity(stamp.Opacity);
                dc.DrawImage(stamp.Source, bounds);
                dc.Pop();
                dc.Pop();
            }
        }
        var bitmap = new RenderTargetBitmap(page.PixelWidth, page.PixelHeight, 96, 96, PixelFormats.Pbgra32);
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }
}
