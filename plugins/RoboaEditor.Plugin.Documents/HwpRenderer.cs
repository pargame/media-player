using System.IO;
using RoboaEditor.Core;

namespace RoboaEditor.Plugin.Documents;

/// <summary>
/// 한글 문서(HWP 5.0, HWPX)를 직접 읽어 쪽으로 나눠 그린다. 한글 프로그램 없이 글자·표·그림을 보여 주는 것이 목적이라
/// 쪽 경계와 글꼴은 원본과 다를 수 있다.
/// </summary>
public sealed class HwpRenderer : IDocumentRenderer
{
    public string Name => "한글 문서 읽기";

    public IReadOnlyCollection<string> Extensions { get; } = [".hwp", ".hwpx"];

    public IDocument Open(string path)
    {
        var sections = Path.GetExtension(path).Equals(".hwpx", StringComparison.OrdinalIgnoreCase)
            ? HwpxReader.Read(path)
            : HwpReader.Read(path);
        if (sections.Count == 0) throw new InvalidDataException("문서에 본문이 없어요");
        return new LaidOutDocument(sections);
    }
}
