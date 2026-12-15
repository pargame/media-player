using System.IO;
using System.Runtime.InteropServices;
using RoboaEditor.Core;

namespace RoboaEditor.Plugin.Documents;

/// <summary>
/// Word 문서를 읽어 쪽으로 나눠 그린다. .docx는 직접 읽고, 예전 형식 .doc는 이 PC에 Word가 있을 때만
/// Word에게 .docx로 바꾸게 한 뒤 읽는다.
/// </summary>
public sealed class WordRenderer : IDocumentRenderer
{
    public string Name => "Word 문서 읽기";

    public IReadOnlyCollection<string> Extensions { get; } = [".docx", ".docm", ".doc"];

    public IDocument Open(string path)
    {
        if (!Path.GetExtension(path).Equals(".doc", StringComparison.OrdinalIgnoreCase)) return Lay(DocxReader.Read(path));
        var converted = ConvertWithWord(path);
        try
        {
            return Lay(DocxReader.Read(converted));
        }
        finally
        {
            File.Delete(converted);
        }
    }

    private static LaidOutDocument Lay(List<DocSection> sections) =>
        sections.Count == 0 ? throw new InvalidDataException("문서에 본문이 없어요") : new LaidOutDocument(sections);

    /// <summary>설치된 Word를 화면에 띄우지 않고 불러서 .doc를 임시 .docx로 저장한다.</summary>
    private static string ConvertWithWord(string path)
    {
        var type = Type.GetTypeFromProgID("Word.Application")
                   ?? throw new NotSupportedException("이 PC에는 Microsoft Word가 없어서 .doc 파일을 열 수 없어요. Word가 있는 PC에서 .docx로 저장한 뒤 열어 주세요.");
        var output = Path.Combine(Path.GetTempPath(), $"viewer-{Guid.NewGuid():N}.docx");
        dynamic word = Activator.CreateInstance(type)!;
        try
        {
            word.Visible = false;
            word.DisplayAlerts = 0;
            // 암호가 걸린 문서에서 암호 창이 뜨지 않도록 아무 암호나 넘겨 실패하게 한다.
            dynamic document = word.Documents.Open(path, false, true, false, "\u0001", "\u0001", false, "\u0001", "\u0001",
                Type.Missing, Type.Missing, false, false, Type.Missing, true);
            try
            {
                const int wdFormatDocumentDefault = 16;
                document.SaveAs2(output, wdFormatDocumentDefault);
            }
            finally
            {
                document.Close(false);
                Marshal.FinalReleaseComObject(document);
            }
        }
        catch (COMException ex)
        {
            File.Delete(output);
            throw new InvalidDataException($"Word가 이 파일을 열지 못했어요: {ex.Message}", ex);
        }
        finally
        {
            word.Quit(false);
            Marshal.FinalReleaseComObject(word);
        }
        return output;
    }
}
