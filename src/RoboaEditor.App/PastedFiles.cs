using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RoboaEditor.App;

/// <summary>
/// 클립보드에 든 것을 탭으로 열 수 있게 한다. 복사한 파일은 그 파일을, 그림·표·글은 임시 폴더에 쓴 파일을 돌려준다.
/// 임시 파일은 붙여 넣을 때마다 따로 만든 폴더에 두고, 탭을 저장하거나 닫으면 지운다.
/// </summary>
internal static class PastedFiles
{
    public const string TextName = "붙여넣은 글";
    public const string ImageName = "붙여넣은 사진";
    public const string TableName = "붙여넣은 표";

    private static readonly string Root = Path.Combine(Path.GetTempPath(), AppInfo.Name, "붙여넣기");

    /// <summary>클립보드에 든 것. Files는 복사한 파일들, Path는 그림·표·글을 써 둔 임시 파일이고 둘 다 없으면 붙여 넣을 것이 없다.</summary>
    public sealed record Pasted(IReadOnlyList<string>? Files, string? Path);

    /// <summary>클립보드를 읽는다. 다른 프로그램이 클립보드를 쥐고 있어 읽지 못하면 null.</summary>
    public static Pasted? Read()
    {
        try
        {
            var data = Clipboard.GetDataObject();
            if (data is null) return new Pasted(null, null);
            if (data.GetData(DataFormats.FileDrop) is string[] files && files.Where(File.Exists).ToList() is { Count: > 0 } existing)
                return new Pasted(existing, null);
            if (ImageOf(data) is { } png) return new Pasted(null, Write(ImageName + ".png", png));
            if (data.GetData(DataFormats.UnicodeText) is string { Length: > 0 } text)
            {
                return IsCells(data, text)
                    ? new Pasted(null, Write(TableName + ".csv", Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(ToCsv(TableText.ParseClipboard(text)))).ToArray()))
                    : new Pasted(null, Write(TextName + ".txt", Encoding.UTF8.GetBytes(text)));
            }
            return new Pasted(null, null);
        }
        catch (Exception ex) when (ex is COMException or ExternalException)
        {
            return null;
        }
    }

    /// <summary>캡처 도구는 PNG를 함께 넣으므로 그것을 그대로 쓰고, 없으면 비트맵을 PNG로 바꾼다.</summary>
    private static byte[]? ImageOf(IDataObject data)
    {
        if (data.GetData("PNG") is MemoryStream png && png.Length > 0) return png.ToArray();
        if (!data.GetDataPresent(DataFormats.Bitmap) || Clipboard.GetImage() is not { } image) return null;
        // 클립보드 비트맵은 투명도 칸이 비어 있어 통째로 투명하게 읽히는 일이 있어, 투명도는 버린다.
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(image, PixelFormats.Bgr32, null, 0)));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    /// <summary>엑셀·구글 시트에서 복사한 칸인지. 엑셀은 CSV를, 시트는 표가 든 HTML을 탭으로 나눈 글과 함께 넣는다.</summary>
    private static bool IsCells(IDataObject data, string text) =>
        text.Contains('\t') && (data.GetDataPresent(DataFormats.CommaSeparatedValue) ||
                                data.GetData(DataFormats.Html) is string html && html.Contains("<table", StringComparison.OrdinalIgnoreCase));

    /// <summary>칸들을 CSV 글로 만든다. 쉼표·따옴표·줄바꿈이 든 칸만 큰따옴표로 감싼다.</summary>
    public static string ToCsv(IEnumerable<IEnumerable<string>> rows)
    {
        var builder = new StringBuilder();
        foreach (var row in rows)
        {
            builder.AppendJoin(',', row.Select(cell => cell.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? $"\"{cell.Replace("\"", "\"\"")}\"" : cell));
            builder.Append("\r\n");
        }
        return builder.ToString();
    }

    private static string Write(string name, byte[] content)
    {
        Sweep();
        var folder = Path.Combine(Root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        File.WriteAllBytes(path, content);
        return path;
    }

    /// <summary>path가 붙여 넣으며 만든 임시 파일인지.</summary>
    public static bool IsPasted(string? path) =>
        path is not null && Path.GetFullPath(path).StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>임시 파일과 그 폴더를 지운다. 아직 쥐고 있으면 남겨 두고 다음에 붙여 넣을 때 치운다.</summary>
    public static void Delete(string path)
    {
        if (!IsPasted(path)) return;
        try
        {
            Directory.Delete(Path.GetDirectoryName(Path.GetFullPath(path))!, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    // 앱이 갑자기 꺼져 남은 폴더. 다른 창이 아직 쓰고 있을 수 있으므로 하루 지난 것만 지운다.
    private static void Sweep()
    {
        if (!Directory.Exists(Root)) return;
        foreach (var folder in Directory.EnumerateDirectories(Root))
        {
            try
            {
                if (DateTime.UtcNow - Directory.GetCreationTimeUtc(folder) > TimeSpan.FromDays(1)) Directory.Delete(folder, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
