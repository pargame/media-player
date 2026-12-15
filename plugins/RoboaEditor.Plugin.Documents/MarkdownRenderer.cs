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
        var document = FlowBuilder.Build(MarkdownReader.Parse(text, folder));
        // 쪽으로 나누지 않고 보는 창 너비를 따라 흐르게 한다.
        document.PageWidth = double.NaN;
        document.PageHeight = double.NaN;
        document.MaxPageWidth = PreviewMaxWidth;
        document.PagePadding = new Thickness(40, 30, 40, 40);
        document.Background = Brushes.White;
        FitToWidth(document.Blocks);
        return document;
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
