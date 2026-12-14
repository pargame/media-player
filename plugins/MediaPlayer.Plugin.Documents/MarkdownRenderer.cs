using System.IO;
using MediaPlayer.Core;

namespace MediaPlayer.Plugin.Documents;

/// <summary>마크다운 문서를 A4 쪽으로 나눠 그린다.</summary>
public sealed class MarkdownRenderer : IDocumentRenderer
{
    public string Name => "마크다운 읽기";

    public IReadOnlyCollection<string> Extensions { get; } = [".md", ".markdown"];

    public IDocument Open(string path)
    {
        var sections = MarkdownReader.Read(path);
        if (sections.Count == 0) throw new InvalidDataException("문서에 본문이 없어요");
        return new LaidOutDocument(sections);
    }
}
