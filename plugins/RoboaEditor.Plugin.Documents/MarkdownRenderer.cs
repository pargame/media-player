using System.IO;
using RoboaEditor.Core;

namespace RoboaEditor.Plugin.Documents;

/// <summary>마크다운 문서를 A4 쪽으로 나눠 그리고, 원문을 고쳐 저장할 수 있게 한다.</summary>
public sealed class MarkdownRenderer : IDocumentRenderer, ITextDocumentFormat
{
    public string Name => "마크다운 읽기";

    public IReadOnlyCollection<string> Extensions { get; } = [".md", ".markdown"];

    public IDocument Open(string path)
    {
        var sections = MarkdownReader.Read(path);
        if (sections.Count == 0) throw new InvalidDataException("문서에 본문이 없어요");
        return new LaidOutDocument(sections);
    }

    public TextDocument ReadText(string path) => TextFile.Read(path);

    public void WriteText(TextDocument document, string path) => TextFile.Write(document, path);
}
