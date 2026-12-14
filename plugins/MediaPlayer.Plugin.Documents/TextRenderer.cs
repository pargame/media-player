using System.IO;
using MediaPlayer.Core;

namespace MediaPlayer.Plugin.Documents;

/// <summary>일반 텍스트 파일을 A4 쪽으로 나눠 그린다. 인코딩은 BOM, UTF-8, CP949 순서로 알아낸다.</summary>
public sealed class TextRenderer : IDocumentRenderer
{
    public string Name => "텍스트 문서 읽기";

    public IReadOnlyCollection<string> Extensions { get; } = [".txt"];

    public IDocument Open(string path)
    {
        var sections = MarkdownReader.ReadPlain(path);
        if (sections.Count == 0) throw new InvalidDataException("문서에 본문이 없어요");
        return new LaidOutDocument(sections);
    }
}
