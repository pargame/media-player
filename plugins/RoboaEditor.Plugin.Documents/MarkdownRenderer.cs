using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using RoboaEditor.Core;

namespace RoboaEditor.Plugin.Documents;

/// <summary>마크다운 문서를 A4 쪽으로 나눠 그리고, 원문을 고쳐 저장하며, 고치는 동안 미리보기를 만든다.</summary>
public sealed class MarkdownRenderer : IDocumentRenderer, ITextDocumentFormat, ITextPreviewFormat
{
    // 미리보기 본문 폭의 상한. 쪽 보기와 같은 A4 너비로 두어 줄 길이를 비슷하게 맞춘다.
    private const double PreviewMaxWidth = 794;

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

    public FlowDocument BuildPreview(string text, string folder)
    {
        var section = MarkdownReader.Parse(text, folder);
        var document = FlowBuilder.Build(section);
        // 미리보기를 고칠 때 바뀐 블록을 가려내도록 블록마다 모양을 적어 둔다.
        if (document.Blocks.Count == section.Blocks.Count) document.Tag = section.Blocks.Select(FlowBuilder.Key).ToList();
        // 쪽으로 나누지 않고 보는 창 너비를 따라 흐르게 한다.
        document.PageWidth = double.NaN;
        document.PageHeight = double.NaN;
        document.MaxPageWidth = PreviewMaxWidth;
        document.PagePadding = new Thickness(40, 30, 40, 40);
        document.Background = Brushes.White;
        FitToWidth(document.Blocks);
        return document;
    }

    /// <summary>
    /// 앞뒤로 같은 블록은 두고 그 사이에 바뀐 블록만 새로 만들어 끼운다. 긴 문서를 통째로 다시 그리면 화면이 한참 멈추므로,
    /// 치는 동안에는 이렇게 고친다. 블록을 견줄 수 없는 미리보기면 새로 만든다.
    /// </summary>
    public FlowDocument UpdatePreview(FlowDocument previous, string text, string folder)
    {
        if (previous.Tag is not List<string> oldKeys || oldKeys.Count != previous.Blocks.Count) return BuildPreview(text, folder);
        var section = MarkdownReader.Parse(text, folder);
        if (section.Blocks.Count == 0) return BuildPreview(text, folder);
        var keys = section.Blocks.Select(FlowBuilder.Key).ToList();
        var head = 0;
        while (head < keys.Count && head < oldKeys.Count && keys[head] == oldKeys[head]) head++;
        var tail = 0;
        while (tail < keys.Count - head && tail < oldKeys.Count - head && keys[^(tail + 1)] == oldKeys[^(tail + 1)]) tail++;
        var old = previous.Blocks.ToList();
        for (var i = head; i < old.Count - tail; i++) previous.Blocks.Remove(old[i]);
        var fresh = FlowBuilder.BuildBlocks(section, section.Blocks.Skip(head).Take(keys.Count - head - tail));
        FitToWidth(fresh);
        Block? before = head > 0 ? old[head - 1] : null;
        foreach (var block in fresh)
        {
            if (before is not null) previous.Blocks.InsertAfter(before, block);
            else if (previous.Blocks.FirstBlock is { } first) previous.Blocks.InsertBefore(first, block);
            else previous.Blocks.Add(block);
            before = block;
        }
        previous.Tag = keys;
        return previous;
    }

    /// <summary>쪽 보기는 A4 너비에 맞춘 고정 크기로 표와 그림을 만드므로, 미리보기에서는 창이 좁아도 넘치지 않게 비율로 바꾼다.</summary>
    private static void FitToWidth(IEnumerable<Block> blocks)
    {
        foreach (var block in blocks)
        {
            switch (block)
            {
                case Table table:
                    // WPF 표는 비율 값이 크면 첫 칸이 너비를 다 가져가므로 합이 1이 되게 나눈다.
                    var total = table.Columns.Where(c => c.Width.IsAbsolute).Sum(c => c.Width.Value);
                    if (total > 0)
                        foreach (var column in table.Columns.Where(c => c.Width.IsAbsolute))
                            column.Width = new GridLength(column.Width.Value / total, GridUnitType.Star);
                    foreach (var cell in table.RowGroups.SelectMany(g => g.Rows).SelectMany(r => r.Cells)) FitToWidth(cell.Blocks);
                    break;
                case Section section:
                    FitToWidth(section.Blocks);
                    break;
                case List list:
                    foreach (var item in list.ListItems) FitToWidth(item.Blocks);
                    break;
                case Paragraph paragraph:
                    foreach (var container in paragraph.Inlines.OfType<InlineUIContainer>())
                        if (container.Child is Image image) FitImage(image);
                    break;
                case BlockUIContainer { Child: Image image }:
                    FitImage(image);
                    break;
            }
        }
    }

    private static void FitImage(Image image)
    {
        if (double.IsNaN(image.Width)) return;
        image.MaxWidth = image.Width;
        image.Width = image.Height = double.NaN;
        image.Stretch = Stretch.Uniform;
    }
}
