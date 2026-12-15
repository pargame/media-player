using System.IO;
using System.Text;
using RoboaViewer.Core;
using RoboaViewer.Plugin.Documents;

namespace RoboaViewer.Tests;

public static class TextFileTests
{
    private static readonly ITextDocumentFormat Format = new TextRenderer();

    private static string Temp(byte[] bytes)
    {
        var path = Path.Combine(Path.GetTempPath(), $"roboa-text-{Guid.NewGuid():N}.txt");
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static byte[] Edit(byte[] original, Func<string, string> change)
    {
        var path = Temp(original);
        try
        {
            var document = Format.ReadText(path);
            Format.WriteText(document with { Text = change(document.Text) }, path);
            return File.ReadAllBytes(path);
        }
        finally
        {
            File.Delete(path);
        }
    }

    public static void 고치지_않고_저장하면_파일이_그대로다()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        byte[][] files =
        [
            [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes("가나다\r\n둘째 줄\r\n")],
            Encoding.UTF8.GetBytes("BOM 없는 UTF-8\n줄 끝은 LF\n"),
            Encoding.GetEncoding(949).GetBytes("한글 Windows 기본 인코딩\r\n둘째 줄"),
            [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("UTF-16\r\n둘째 줄\r\n")],
            [],
        ];
        foreach (var file in files) Check.Equal(Convert.ToHexString(file), Convert.ToHexString(Edit(file, text => text)));
    }

    public static void 고친_글은_원래_인코딩과_줄_끝_모양으로_쓴다()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var korean = Encoding.GetEncoding(949);
        // 입력 상자에서 Enter를 치면 \r\n이 들어가지만, LF로 된 파일은 LF로 남는다.
        Check.Equal("첫 줄\n새 줄\n끝\n", Encoding.UTF8.GetString(Edit(Encoding.UTF8.GetBytes("첫 줄\n끝\n"), text => text.Replace("첫 줄\n", "첫 줄\r\n새 줄\r\n"))));
        Check.Equal("가나다\r\n라마바", korean.GetString(Edit(korean.GetBytes("가나다"), text => text + "\n라마바")));
        var withBom = Edit([.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes("가")], text => text + "나");
        Check.Equal("EFBBBF", Convert.ToHexString(withBom.AsSpan(0, 3)));
        Check.Equal("가나", Encoding.UTF8.GetString(withBom.AsSpan(3)));
    }

    public static void 원래_인코딩에_없는_글자를_넣으면_UTF8로_바꿔_쓴다()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var saved = Edit(Encoding.GetEncoding(949).GetBytes("한글 문서"), text => text + " ✔ 😀");
        Check.Equal("EFBBBF", Convert.ToHexString(saved.AsSpan(0, 3)));
        Check.Equal("한글 문서 ✔ 😀", Encoding.UTF8.GetString(saved.AsSpan(3)));
    }

    public static void 마크다운도_원문을_고쳐_저장한다()
    {
        ITextDocumentFormat markdown = new MarkdownRenderer();
        var path = Temp(Encoding.UTF8.GetBytes("# 제목\n\n- 항목\n"));
        try
        {
            var document = markdown.ReadText(path);
            markdown.WriteText(document with { Text = document.Text.Replace("제목", "새 제목") }, path);
            Check.Equal("# 새 제목\n\n- 항목\n", File.ReadAllText(path));
            using var shown = ((IDocumentRenderer)markdown).Open(path);
            Check.Equal(1, shown.PageCount);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
