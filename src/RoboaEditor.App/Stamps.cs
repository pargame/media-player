using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RoboaEditor.App;

/// <summary>도장·로고로 쓸 그림 한 장. 배경을 지운 그림은 지우는 정도마다 처음 쓸 때 한 번만 만든다.</summary>
internal sealed class StampImage(string path, BitmapSource original)
{
    // 슬라이더를 오가며 고르는 동안 다시 만들지 않도록 최근 몇 단계만 남겨 둔다.
    private const int CacheSize = 4;
    private readonly Dictionary<int, BitmapSource> _clean = [];

    public string Path { get; } = path;
    public BitmapSource Original { get; } = original;

    public BitmapSource Get(bool removeBackground, int level)
    {
        if (!removeBackground) return Original;
        if (_clean.TryGetValue(level, out var cached)) return cached;
        if (_clean.Count >= CacheSize) _clean.Clear();
        return _clean[level] = StampImaging.RemoveBackground(Original, level);
    }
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
    public bool RemoveBackground { get; set; }

    /// <summary>배경을 지우는 정도. 0이면 그림에 맞춰 자동으로 정한 만큼, 음수면 덜, 양수면 더 지운다(StampImaging.MaxLevel까지).</summary>
    public int BackgroundLevel { get; set; }

    public BitmapSource Source => Image.Get(RemoveBackground, BackgroundLevel);

    /// <summary>저장·인쇄하는 동안 도장을 옮겨도 결과가 바뀌지 않도록 떠 둔 사본.</summary>
    public PlacedStamp Copy() => new(Image)
    {
        Page = Page, AllPages = AllPages, X = X, Y = Y, Width = Width,
        Rotation = Rotation, Opacity = Opacity, RemoveBackground = RemoveBackground, BackgroundLevel = BackgroundLevel,
    };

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
    // 어셈블리 이름이 MediaPlayer였던 1.3.1까지 도장 목록을 두던 이름.
    private const string LegacyAppName = "MediaPlayer";

    public static string Folder { get; } = FindFolder();

    private static string FindFolder()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        // 실행 파일 이름이 아니라 어셈블리 이름을 써서, 받은 실행 파일의 이름을 바꿔도 같은 목록을 쓴다.
        var name = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name ?? LegacyAppName;
        var folder = System.IO.Path.Combine(appData, name, "Stamps");
        var legacy = System.IO.Path.Combine(appData, LegacyAppName, "Stamps");
        if (!Directory.Exists(folder) && Directory.Exists(legacy) && !string.Equals(folder, legacy, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(folder)!);
                Directory.Move(legacy, folder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 옮기지 못하면 예전 목록을 그대로 쓴다.
                return legacy;
            }
        }
        return folder;
    }

    public static IReadOnlyList<string> Files() =>
        Directory.Exists(Folder)
            ? Directory.EnumerateFiles(Folder).OrderBy(File.GetCreationTimeUtc).ToList()
            : [];

    /// <summary>그림을 목록에 넣는다. 이미 목록에 같은 내용의 그림이 있으면 새로 복사하지 않고 그것을 돌려준다.</summary>
    public static string Add(string source)
    {
        Directory.CreateDirectory(Folder);
        var full = System.IO.Path.GetFullPath(source);
        if (string.Equals(System.IO.Path.GetDirectoryName(full)?.TrimEnd('\\'), Folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return full;
        var length = new FileInfo(full).Length;
        var hash = Hash(full);
        foreach (var existing in Files())
            if (new FileInfo(existing).Length == length && Hash(existing).AsSpan().SequenceEqual(hash)) return existing;
        var target = ImageFiles.UniquePath(System.IO.Path.Combine(Folder, System.IO.Path.GetFileName(source)));
        File.Copy(source, target);
        File.SetCreationTimeUtc(target, DateTime.UtcNow);
        return target;
    }

    private static byte[] Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return System.Security.Cryptography.SHA256.HashData(stream);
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
    /// <summary>지우는 정도의 끝값. 한 단계마다 자동으로 정한 문턱을 2의 1/5제곱배씩 줄이거나 늘려서, 끝에서는 1/4배와 4배가 된다.</summary>
    public const int MaxLevel = 10;

    /// <summary>
    /// 그림의 배경을 투명하게 한다. 배경색은 가장자리 띠에서 네 모서리 쪽마다 중앙값으로 어림하고 그 사이를 이어 붙여서,
    /// 사진으로 찍어 한쪽이 어두워진 종이도 배경으로 본다. 색마다 배경색에서 떨어진 만큼만 남겨(color to alpha)
    /// 번진 가장자리가 자연스럽고, 가장자리 띠의 얼룩 정도로 흔들리는 색은 지운다.
    /// </summary>
    public static BitmapSource RemoveBackground(BitmapSource source, int level = 0)
    {
        var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var width = converted.PixelWidth;
        var height = converted.PixelHeight;
        var stride = width * 4;
        var pixels = new byte[stride * height];
        converted.CopyPixels(pixels, stride, 0);

        var (corners, noise) = EstimateBackground(pixels, width, height);
        // 배경의 흔들림이 클수록 더 많이 지운다.
        var threshold = Math.Clamp((noise * 3 + 14) / 255.0, 0.06, 0.35);
        threshold = Math.Clamp(threshold * Math.Pow(2, Math.Clamp(level, -MaxLevel, MaxLevel) / 5.0), 0.015, 0.7);
        var background = new double[3];
        for (var y = 0; y < height; y++)
        {
            var v = height > 1 ? y / (double)(height - 1) : 0;
            for (var x = 0; x < width; x++)
            {
                var u = width > 1 ? x / (double)(width - 1) : 0;
                for (var c = 0; c < 3; c++)
                {
                    var top = corners[0][c] + (corners[1][c] - corners[0][c]) * u;
                    var bottom = corners[2][c] + (corners[3][c] - corners[2][c]) * u;
                    background[c] = top + (bottom - top) * v;
                }
                var i = y * stride + x * 4;
                var alpha = 0.0;
                for (var c = 0; c < 3; c++) alpha = Math.Max(alpha, Distance(pixels[i + c], background[c]));
                if (alpha <= threshold)
                {
                    pixels[i + 3] = 0;
                    continue;
                }
                for (var c = 0; c < 3; c++)
                    pixels[i + c] = (byte)Math.Clamp(Math.Round(background[c] + (pixels[i + c] - background[c]) / alpha), 0, 255);
                // 문턱 바로 위는 부드럽게 이어지도록 한 번 더 줄이고, 진한 색은 로고처럼 또렷하게 남도록 조금 올린다.
                var ramp = Math.Min(1, (alpha - threshold) / threshold);
                pixels[i + 3] = (byte)Math.Round(pixels[i + 3] * Math.Min(1, alpha / 0.85) * ramp);
            }
        }
        var result = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        result.Freeze();
        return result;
    }

    // 배경색 b에서 값 p가 떨어진 정도(0~1). 배경보다 어두우면 0까지, 밝으면 255까지의 거리에 대한 비율이다.
    private static double Distance(byte p, double b) =>
        p < b ? (b - p) / Math.Max(1, b) : (p - b) / Math.Max(1, 255 - b);

    /// <summary>가장자리 띠의 픽셀을 네 모서리(왼쪽 위, 오른쪽 위, 왼쪽 아래, 오른쪽 아래) 쪽으로 나눠 색마다 중앙값을 낸다.</summary>
    private static (double[][] Corners, double Noise) EstimateBackground(byte[] pixels, int width, int height)
    {
        var band = Math.Max(1, Math.Min(width, height) / 50);
        var groups = Enumerable.Range(0, 4).Select(_ => new List<int>()).ToArray();
        for (var y = 0; y < height; y++)
        {
            var edgeRow = y < band || y >= height - band;
            for (var x = 0; x < width; x++)
            {
                if (!edgeRow && x >= band && x < width - band) continue;
                var i = (y * width + x) * 4;
                if (pixels[i + 3] < 128) continue;
                groups[(y < height / 2 ? 0 : 2) + (x < width / 2 ? 0 : 1)].Add(i);
            }
        }
        var all = groups.SelectMany(g => g).ToList();
        var noise = 0.0;
        var corners = new double[4][];
        for (var k = 0; k < 4; k++)
        {
            var group = groups[k].Count > 0 ? groups[k] : all;
            if (group.Count == 0)
            {
                corners[k] = [255, 255, 255];
                continue;
            }
            corners[k] = new double[3];
            for (var c = 0; c < 3; c++)
            {
                var values = group.Select(i => (int)pixels[i + c]).Order().ToList();
                var median = values[values.Count / 2];
                corners[k][c] = median;
                var deviations = values.Select(v => Math.Abs(v - median)).Order().ToList();
                noise = Math.Max(noise, deviations[deviations.Count / 2]);
            }
        }
        return (corners, noise);
    }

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
