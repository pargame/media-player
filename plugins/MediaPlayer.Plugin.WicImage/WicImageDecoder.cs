using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MediaPlayer.Core;

namespace MediaPlayer.Plugin.WicImage;

/// <summary>
/// Windows에 설치된 WIC 코덱으로 사진을 연다. WebP·HEIC·AVIF는 Microsoft Store의
/// 이미지 확장 프로그램이 깔려 있어야 열린다.
/// </summary>
public sealed class WicImageDecoder : IAnimatedImageDecoder
{
    public string Name => "Windows 이미지 디코더";

    public IReadOnlyCollection<string> Extensions { get; } =
    [
        ".jpg", ".jpeg", ".jfif", ".png", ".bmp", ".gif", ".tif", ".tiff", ".ico",
        ".webp", ".heic", ".heif", ".avif", ".jxr", ".wdp",
    ];

    public ImageSource Decode(string path)
    {
        using var stream = SharedFile.OpenRead(path);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var frame = decoder.Frames[0];
        var result = ApplyOrientation(frame, ReadOrientation(frame));
        result.Freeze();
        return result;
    }

    // 장면을 모두 합성해 메모리에 들고 있으므로, 너무 큰 GIF는 첫 장면만 보여 준다.
    private const long MaxAnimationBytes = 512L << 20;

    public IReadOnlyList<AnimationFrame>? DecodeAnimation(string path)
    {
        if (!string.Equals(Path.GetExtension(path), ".gif", StringComparison.OrdinalIgnoreCase)) return null;
        using var stream = SharedFile.OpenRead(path);
        var decoder = new GifBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        if (decoder.Frames.Count < 2) return null;

        var width = ReadInt(decoder.Metadata, "/logscrdesc/Width") ?? decoder.Frames[0].PixelWidth;
        var height = ReadInt(decoder.Metadata, "/logscrdesc/Height") ?? decoder.Frames[0].PixelHeight;
        if ((long)width * height * 4 * decoder.Frames.Count > MaxAnimationBytes) return null;

        var canvas = new int[width * height];
        var frames = new List<AnimationFrame>(decoder.Frames.Count);
        foreach (var frame in decoder.Frames)
        {
            var meta = frame.Metadata as BitmapMetadata;
            var left = ReadInt(meta, "/imgdesc/Left") ?? 0;
            var top = ReadInt(meta, "/imgdesc/Top") ?? 0;
            // 단위는 1/100초. 0이나 아주 짧은 값은 브라우저처럼 0.1초로 본다.
            var delay = ReadInt(meta, "/grctlext/Delay") ?? 0;
            var disposal = ReadInt(meta, "/grctlext/Disposal") ?? 0;
            var restore = disposal == 3 ? (int[])canvas.Clone() : null;

            var w = frame.PixelWidth;
            var h = frame.PixelHeight;
            var pixels = new int[w * h];
            new FormatConvertedBitmap(frame, PixelFormats.Pbgra32, null, 0).CopyPixels(pixels, w * 4, 0);
            for (var y = 0; y < h; y++)
            {
                var cy = top + y;
                if (cy < 0 || cy >= height) continue;
                for (var x = 0; x < w; x++)
                {
                    var cx = left + x;
                    var pixel = pixels[y * w + x];
                    if (cx < 0 || cx >= width || (pixel >>> 24) == 0) continue;
                    canvas[cy * width + cx] = pixel;
                }
            }

            var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, canvas, width * 4);
            image.Freeze();
            frames.Add(new AnimationFrame(image, TimeSpan.FromMilliseconds(delay < 2 ? 100 : delay * 10)));

            if (disposal == 2)
            {
                for (var y = Math.Max(0, top); y < Math.Min(height, top + h); y++)
                    Array.Clear(canvas, y * width + Math.Max(0, left), Math.Max(0, Math.Min(width, left + w) - Math.Max(0, left)));
            }
            else if (restore is not null)
            {
                canvas = restore;
            }
        }
        return frames;
    }

    private static int? ReadInt(BitmapMetadata? metadata, string query)
    {
        try
        {
            return metadata?.GetQuery(query) is { } value ? Convert.ToInt32(value) : null;
        }
        catch (Exception ex) when (ex is NotSupportedException or ArgumentException or InvalidCastException)
        {
            return null;
        }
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
