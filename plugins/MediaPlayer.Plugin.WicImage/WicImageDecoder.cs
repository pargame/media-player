using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MediaPlayer.Core;

namespace MediaPlayer.Plugin.WicImage;

/// <summary>
/// Windows에 설치된 WIC 코덱으로 사진을 연다. WebP·HEIC·AVIF는 Microsoft Store의
/// 이미지 확장 프로그램이 깔려 있어야 열린다.
/// </summary>
public sealed class WicImageDecoder : IImageDecoder
{
    public string Name => "Windows 이미지 디코더";

    public IReadOnlyCollection<string> Extensions { get; } =
    [
        ".jpg", ".jpeg", ".jfif", ".png", ".bmp", ".gif", ".tif", ".tiff", ".ico",
        ".webp", ".heic", ".heif", ".avif", ".jxr", ".wdp",
    ];

    public ImageSource Decode(string path)
    {
        using var stream = File.OpenRead(path);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var frame = decoder.Frames[0];
        var result = ApplyOrientation(frame, ReadOrientation(frame));
        result.Freeze();
        return result;
    }

    private static int ReadOrientation(BitmapFrame frame)
    {
        if (frame.Metadata is not BitmapMetadata metadata) return 1;
        foreach (var query in new[] { "System.Photo.Orientation", "/app1/ifd/{ushort=274}" })
        {
            try
            {
                if (metadata.GetQuery(query) is ushort value) return value;
            }
            catch (NotSupportedException)
            {
            }
            catch (ArgumentException)
            {
            }
        }
        return 1;
    }

    // 휴대폰 사진은 EXIF 방향값으로 회전 정보를 남긴다. 5·7(대각 뒤집기)은 드물어 처리하지 않는다.
    private static BitmapSource ApplyOrientation(BitmapSource source, int orientation)
    {
        Transform? transform = orientation switch
        {
            2 => new ScaleTransform(-1, 1),
            3 => new RotateTransform(180),
            4 => new ScaleTransform(1, -1),
            6 => new RotateTransform(90),
            8 => new RotateTransform(270),
            _ => null,
        };
        return transform is null ? source : new TransformedBitmap(source, transform);
    }
}
