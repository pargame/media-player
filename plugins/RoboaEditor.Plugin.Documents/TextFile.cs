using System.IO;
using System.Text;
using RoboaEditor.Core;

namespace RoboaEditor.Plugin.Documents;

/// <summary>텍스트 파일 읽기와 쓰기. 읽을 때 알아낸 인코딩과 줄 끝 모양을 기억해 두었다가 쓸 때 그대로 쓴다.</summary>
internal static class TextFile
{
    private sealed record Layout(Encoding Encoding, string NewLine);

    static TextFile() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>BOM이 있으면 그 인코딩으로, 없으면 UTF-8로 읽어 보고, 깨지면 한글 Windows 기본 인코딩(CP949)으로 읽는다.</summary>
    public static TextDocument Read(string path)
    {
        var bytes = SharedFile.ReadAllBytes(path);
        var (encoding, text) = Decode(bytes);
        var newLine = text.Contains("\r\n") ? "\r\n" : text.Contains('\n') ? "\n" : text.Contains('\r') ? "\r" : "\r\n";
        return new TextDocument(text, new Layout(encoding, newLine));
    }

    private static (Encoding, string) Decode(byte[] bytes)
    {
        if (bytes is [0xEF, 0xBB, 0xBF, ..]) return (new UTF8Encoding(true), Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3));
        if (bytes is [0xFF, 0xFE, ..]) return (new UnicodeEncoding(false, true), Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2));
        if (bytes is [0xFE, 0xFF, ..]) return (new UnicodeEncoding(true, true), Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2));
        try
        {
            return (new UTF8Encoding(false), new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes));
        }
        catch (DecoderFallbackException)
        {
            var korean = Encoding.GetEncoding(949);
            return (korean, korean.GetString(bytes));
        }
    }

    public static void Write(TextDocument document, string path)
    {
        var layout = document.Format as Layout ?? new Layout(new UTF8Encoding(false), "\r\n");
        var text = document.Text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", layout.NewLine);
        var encoding = layout.Encoding;
        byte[] body;
        try
        {
            // CP949로 읽은 파일에 그 인코딩에 없는 글자를 넣었으면, 물음표로 바뀌지 않게 UTF-8(BOM)로 바꿔 쓴다.
            body = Encoding.GetEncoding(encoding.CodePage, EncoderFallback.ExceptionFallback, DecoderFallback.ReplacementFallback).GetBytes(text);
        }
        catch (EncoderFallbackException)
        {
            encoding = new UTF8Encoding(true);
            body = encoding.GetBytes(text);
        }
        AtomicFile.Write(path, stream =>
        {
            stream.Write(encoding.GetPreamble());
            stream.Write(body);
        });
    }
}
