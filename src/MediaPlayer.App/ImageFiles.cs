using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MediaPlayer.App;

/// <summary>그림을 파일로 저장하는 도구. 어느 스레드에서 불러도 되도록 Freeze된 그림만 다룬다.</summary>
internal static class ImageFiles
{
    public const int JpegQuality = 92;

    public static void Save(BitmapSource image, string path)
    {
        BitmapEncoder encoder = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => new JpegBitmapEncoder { QualityLevel = JpegQuality },
            ".png" => new PngBitmapEncoder(),
            var ext => throw new NotSupportedException($"{ext} 형식으로는 저장할 수 없어요"),
        };
        var source = encoder is JpegBitmapEncoder ? FlattenOnWhite(image) : image;
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    public static byte[] EncodeJpeg(BitmapSource image)
    {
        var encoder = new JpegBitmapEncoder { QualityLevel = JpegQuality };
        encoder.Frames.Add(BitmapFrame.Create(FlattenOnWhite(image)));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    /// <summary>JPEG에는 투명도가 없으므로, 투명한 부분을 검게 두지 않고 흰 바탕 위에 합친다.</summary>
    public static BitmapSource FlattenOnWhite(BitmapSource image)
    {
        var width = image.PixelWidth;
        var height = image.PixelHeight;
        var pixels = new byte[width * height * 4];
        new FormatConvertedBitmap(image, PixelFormats.Pbgra32, null, 0).CopyPixels(pixels, width * 4, 0);
        var output = new byte[width * height * 3];
        for (int i = 0, o = 0; i < pixels.Length; i += 4, o += 3)
        {
            var inverse = 255 - pixels[i + 3];
            output[o] = (byte)Math.Min(255, pixels[i] + inverse);
            output[o + 1] = (byte)Math.Min(255, pixels[i + 1] + inverse);
            output[o + 2] = (byte)Math.Min(255, pixels[i + 2] + inverse);
        }
        var result = BitmapSource.Create(width, height, image.DpiX, image.DpiY, PixelFormats.Bgr24, null, output, width * 3);
        result.Freeze();
        return result;
    }

    /// <summary>같은 이름의 파일이 있으면 "이름 (2).확장자"처럼 비어 있는 이름을 찾는다.</summary>
    public static string UniquePath(string path)
    {
        if (!File.Exists(path)) return path;
        var folder = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (var i = 2; ; i++)
        {
            var candidate = Path.Combine(folder, $"{name} ({i}){ext}");
            if (!File.Exists(candidate)) return candidate;
        }
    }
}
