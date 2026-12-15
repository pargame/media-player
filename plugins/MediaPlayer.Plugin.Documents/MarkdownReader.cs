using MediaPlayer.Core;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media.Imaging;
using Markdig;
using Markdig.Extensions.Footnotes;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Extensions.Yaml;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using MdTable = Markdig.Extensions.Tables.Table;
using MdTableCell = Markdig.Extensions.Tables.TableCell;
using MdTableRow = Markdig.Extensions.Tables.TableRow;

namespace MediaPlayer.Plugin.Documents;

/// <summary>
/// 마크다운을 Markdig로 해석해서 공통 모델로 옮긴다. 모양은 GitHub에서 보는 것과 비슷하게 맞추고,
/// 인터넷 주소의 그림은 내려받지 않고 자리만 글자로 표시한다.
/// </summary>
internal sealed partial class MarkdownReader
{
    private const string BodyFont = "Segoe UI";
    private const string HangulFont = "Malgun Gothic";
    private const string CodeFont = "Consolas";
    private const double BodySize = 14.667;
    private const double ListIndent = 24;
    private const uint TextColor = 0xFF1F2328;
    private const uint MutedColor = 0xFF59636E;
    private const uint LinkColor = 0xFF0969DA;
    private const uint LineColor = 0xFFD1D9E0;
    private const uint CodeFill = 0xFFF2F4F6;

    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UseAdvancedExtensions()
        .UseYamlFrontMatter()
        .Build();

    private static readonly CharStyle Body = new(BodyFont, HangulFont, BodySize, false, false, false, false, TextColor, 0);
    private static readonly ParaStyle BodyParagraph = new(TextAlign.Left, 0, 0, 0, 0, 10, LineSpacingKind.Percent, 150);

    private readonly string _folder;

    private MarkdownReader(string path) => _folder = Path.GetDirectoryName(Path.GetFullPath(path)) ?? "";

    public static List<DocSection> Read(string path)
    {
        var document = Markdown.Parse(ReadText(path), Pipeline);
        var reader = new MarkdownReader(path);
        // A4에 2cm 여백.
        var margin = Units.FromMillimeter(20);
        var section = new DocSection(new PageSetup(794, 1123, new Thickness(margin)));
        foreach (var block in document) reader.AddBlock(section.Blocks, block, 0, Body);
        return [section];
    }

    /// <summary>일반 텍스트 파일: 줄마다 문단 하나로, 마크다운과 같은 쪽 모양에 고정폭이 아닌 본문 글꼴로 놓는다.</summary>
    public static List<DocSection> ReadPlain(string path)
    {
        var margin = Units.FromMillimeter(20);
        var section = new DocSection(new PageSetup(794, 1123, new Thickness(margin)));
        foreach (var line in ReadText(path).Replace("\r\n", "\n").Split('\n'))
        {
            var paragraph = new DocParagraph(BodyParagraph with { After = 0 });
            paragraph.Inlines.Add(new DocText(line.Replace("\t", "    "), Body));
            section.Blocks.Add(paragraph);
        }
        return [section];
    }

    /// <summary>BOM이 없으면 UTF-8로 읽어 보고, 깨지면 한글 Windows 기본 인코딩(CP949)으로 읽는다.</summary>
    private static string ReadText(string path)
    {
        var bytes = SharedFile.ReadAllBytes(path);
        using (var probe = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true))
        {
            try { return probe.ReadToEnd(); }
            catch (DecoderFallbackException) { }
        }
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(949).GetString(bytes);
    }

    private void AddBlock(List<DocBlock> output, Block block, int depth, CharStyle style)
    {
        switch (block)
        {
            case YamlFrontMatterBlock or LinkReferenceDefinitionGroup:
                break;

            case HeadingBlock heading:
            {
                var (scale, before) = heading.Level switch { 1 => (2.0, 18), 2 => (1.5, 18), 3 => (1.25, 14), 4 => (1.0, 12), 5 => (0.875, 10), _ => (0.85, 10) };
                var headingStyle = style with { Size = BodySize * scale, Bold = true, Color = heading.Level == 6 ? MutedColor : style.Color };
                var paragraph = new DocParagraph(BodyParagraph with { Before = before, After = heading.Level <= 2 ? 4 : 8, LineValue = 125 });
                AddInlines(paragraph.Inlines, heading.Inline, headingStyle);
                output.Add(paragraph);
                if (heading.Level <= 2) output.Add(new DocRule { Full = true });
                break;
            }

            case ParagraphBlock paragraphBlock:
            {
                var paragraph = new DocParagraph(BodyParagraph with { Left = depth * ListIndent });
                AddInlines(paragraph.Inlines, paragraphBlock.Inline, style);
                output.Add(paragraph);
                break;
            }

            case ListBlock list:
                AddList(output, list, depth, style);
                break;

            case QuoteBlock quote:
            {
                var left = new BorderLine(3, LineColor);
                var box = new DocBox
                {
                    Border = new BorderFill(left, BorderLine.None, BorderLine.None, BorderLine.None, null),
                    Padding = new Thickness(14, 2, 4, 2),
                };
                foreach (var child in quote) AddBlock(box.Blocks, child, 0, style with { Color = MutedColor });
                output.Add(box);
                break;
            }

            case CodeBlock code:
                output.Add(CodeBox(code.Lines.ToString(), depth));
                break;

            case ThematicBreakBlock:
                output.Add(new DocRule { Full = true });
                break;

            case HtmlBlock html:
                AddHtml(output, html.Lines.ToString(), depth, style);
                break;

            case MdTable table:
                output.Add(ToTable(table, style));
                break;

            case FootnoteGroup group:
                output.Add(new DocRule());
                foreach (var footnote in group.OfType<Footnote>().OrderBy(f => f.Order))
                {
                    var notes = new List<DocBlock>();
                    foreach (var child in footnote) AddBlock(notes, child, 0, style with { Size = BodySize * 0.85 });
                    if (notes.FirstOrDefault() is DocParagraph first)
                        first.Inlines.Insert(0, new DocText($"{footnote.Order}. ", style with { Size = BodySize * 0.85 }));
                    output.AddRange(notes);
                }
                break;

            case LeafBlock leaf when leaf.Inline is not null:
            {
                var paragraph = new DocParagraph(BodyParagraph with { Left = depth * ListIndent });
                AddInlines(paragraph.Inlines, leaf.Inline, style);
                output.Add(paragraph);
                break;
            }

            case ContainerBlock container:
                foreach (var child in container) AddBlock(output, child, depth, style);
                break;
        }
    }

    private void AddList(List<DocBlock> output, ListBlock list, int depth, CharStyle style)
    {
        var number = list.IsOrdered && int.TryParse(list.OrderedStart, out var start) ? start : 1;
        string[] bullets = ["•", "◦", "▪"];
        foreach (var item in list.OfType<ListItemBlock>())
        {
            var head = list.IsOrdered ? $"{number++}{list.OrderedDelimiter} " : bullets[depth % bullets.Length] + " ";
            var blocks = new List<DocBlock>();
            foreach (var child in item) AddBlock(blocks, child, depth + 1, style);
            // 목록 안 문단은 위아래 간격을 줄이고, 머리 글자는 왼쪽으로 내민다.
            foreach (var paragraph in blocks.OfType<DocParagraph>().Where(p => p.Style.Left == (depth + 1) * ListIndent).ToList())
                blocks[blocks.IndexOf(paragraph)] = Restyle(paragraph, paragraph.Style with { After = 3 });
            if (blocks.FirstOrDefault() is DocParagraph first && first.Style.Left == (depth + 1) * ListIndent)
            {
                // 할 일 목록은 체크 상자가 머리 글자를 대신한다.
                var task = first.Inlines.FirstOrDefault() is DocText { Text: "☐ " or "☑ " };
                if (!task) first.Inlines.Insert(0, new DocText(head, style));
                blocks[0] = Restyle(first, first.Style with { Indent = -14 });
            }
            else blocks.Insert(0, Para(head, style, depth + 1));
            output.AddRange(blocks);
        }
        if (output.LastOrDefault() is DocParagraph last) output[^1] = Restyle(last, last.Style with { After = depth == 0 ? 10 : 3 });
    }

    private static DocParagraph Restyle(DocParagraph source, ParaStyle style)
    {
        var copy = new DocParagraph(style) { PageBreakBefore = source.PageBreakBefore };
        copy.Inlines.AddRange(source.Inlines);
        return copy;
    }

    private static DocParagraph Para(string text, CharStyle style, int depth)
    {
        var paragraph = new DocParagraph(BodyParagraph with { Left = depth * ListIndent, After = 3 });
        paragraph.Inlines.Add(new DocText(text, style));
        return paragraph;
    }

    private static DocBox CodeBox(string code, int depth)
    {
        var box = new DocBox
        {
            Border = new BorderFill(BorderLine.None, BorderLine.None, BorderLine.None, BorderLine.None, CodeFill),
            Padding = new Thickness(12, 8, 12, 8),
        };
        var style = new CharStyle(CodeFont, HangulFont, BodySize * 0.9, false, false, false, false, TextColor, 0);
        var paragraph = new DocParagraph(BodyParagraph with { Left = depth * ListIndent, After = 0, LineValue = 140 });
        var lines = code.Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (i > 0) paragraph.Inlines.Add(new DocLineBreak());
            paragraph.Inlines.Add(new DocText(lines[i].Replace("\t", "    "), style));
        }
        box.Blocks.Add(paragraph);
        return box;
    }

    private DocTable ToTable(MdTable source, CharStyle style)
    {
        var rows = source.OfType<MdTableRow>().ToList();
        var columns = Math.Max(1, rows.Count == 0 ? 1 : rows.Max(r => r.Count));
        // 열 너비는 열마다 가장 긴 글자 수에 비례해 본문 폭을 나눈다.
        var weights = new double[columns];
        foreach (var row in rows)
            for (var c = 0; c < row.Count && c < columns; c++)
                weights[c] = Math.Max(weights[c], Math.Clamp(PlainText(row[c]).Length, 3, 40));
        var contentWidth = 794 - 2 * Units.FromMillimeter(20);
        var total = weights.Sum();
        var table = new DocTable();
        table.ColumnWidths.AddRange(weights.Select(w => contentWidth * w / total));

        var line = new BorderLine(1, LineColor);
        for (var r = 0; r < rows.Count; r++)
        {
            var row = rows[r];
            var cells = new List<DocCell>();
            for (var c = 0; c < columns; c++)
            {
                var cell = new DocCell
                {
                    Column = c,
                    Row = r,
                    Width = table.ColumnWidths[c],
                    Padding = new Thickness(8, 4, 8, 4),
                    Border = new BorderFill(line, line, line, line, row.IsHeader ? CodeFill : null),
                };
                var align = c < source.ColumnDefinitions.Count ? source.ColumnDefinitions[c].Alignment : null;
                var cellStyle = row.IsHeader ? style with { Bold = true } : style;
                var paragraph = new DocParagraph(BodyParagraph with
                {
                    After = 0,
                    Align = align switch { TableColumnAlign.Center => TextAlign.Center, TableColumnAlign.Right => TextAlign.Right, _ => TextAlign.Left },
                });
                if (c < row.Count && row[c] is MdTableCell source2)
                    foreach (var leaf in source2.OfType<LeafBlock>())
                        AddInlines(paragraph.Inlines, leaf.Inline, cellStyle);
                cell.Blocks.Add(paragraph);
                cells.Add(cell);
            }
            table.Rows.Add(cells);
        }
        return table;
    }

    private static string PlainText(Block block) => block switch
    {
        LeafBlock { Inline: { } inline } => string.Concat(inline.Descendants<LiteralInline>().Select(l => l.Content.ToString())),
        ContainerBlock container => string.Concat(container.Select(PlainText)),
        _ => "",
    };

    private void AddInlines(List<DocInline> output, ContainerInline? container, CharStyle style)
    {
        if (container is null) return;
        foreach (var inline in container) AddInline(output, inline, style);
    }

    private void AddInline(List<DocInline> output, Inline inline, CharStyle style)
    {
        switch (inline)
        {
            case LiteralInline literal:
                output.Add(new DocText(literal.Content.ToString(), style));
                break;
            case HtmlEntityInline entity:
                output.Add(new DocText(entity.Transcoded.ToString(), style));
                break;
            case CodeInline code:
                output.Add(new DocText(code.Content, style with { LatinFont = CodeFont, Size = style.Size * 0.9, Background = CodeFill }));
                break;
            case LineBreakInline lineBreak:
                if (lineBreak.IsHard) output.Add(new DocLineBreak());
                else output.Add(new DocText(" ", style));
                break;
            case TaskList task:
                output.Add(new DocText(task.Checked ? "☑ " : "☐ ", style));
                break;
            case FootnoteLink link when !link.IsBackLink:
                output.Add(new DocText($"[{link.Footnote.Order}]", style with { Script = 1, Color = LinkColor }));
                break;
            case EmphasisInline emphasis:
                AddInlines(output, emphasis, Emphasize(style, emphasis.DelimiterChar, emphasis.DelimiterCount));
                break;
            case LinkInline { IsImage: true } image:
                output.Add(Image(image.Url, string.Concat(image.Descendants<LiteralInline>().Select(l => l.Content.ToString())), style));
                break;
            case LinkInline link:
                AddInlines(output, link, style with { Color = LinkColor });
                break;
            case AutolinkInline autolink:
                output.Add(new DocText(autolink.Url, style with { Color = LinkColor }));
                break;
            case HtmlInline html:
                if (BreakTag().IsMatch(html.Tag)) output.Add(new DocLineBreak());
                else if (ImageTag().Match(html.Tag) is { Success: true } match) output.Add(Image(match.Groups[1].Value, "", style));
                break;
            case ContainerInline children:
                AddInlines(output, children, style);
                break;
        }
    }

    private static CharStyle Emphasize(CharStyle style, char delimiter, int count) => (delimiter, count) switch
    {
        ('~', >= 2) => style with { Strike = true },
        ('~', 1) => style with { Script = -1 },
        ('^', _) => style with { Script = 1 },
        ('+', _) => style with { Underline = true },
        ('=', _) => style with { Background = 0xFFFFF3A3 },
        (_, >= 2) => style with { Bold = true },
        _ => style with { Italic = true },
    };

    /// <summary>
    /// 파일 옆에 있는 그림과 data: 주소의 그림만 넣는다. 인터넷 주소는 문서를 열 때 밖으로 나가지 않도록 내려받지 않는다.
    /// </summary>
    private DocInline Image(string? url, string alt, CharStyle style)
    {
        var data = LoadImage(url);
        if (data is not null && PixelSize(data) is { } size) return new DocImage(data, size.Width, size.Height);
        var label = string.IsNullOrWhiteSpace(alt) ? Path.GetFileName(url ?? "") : alt;
        return new DocText($"[그림: {label}]", style with { Color = MutedColor, Italic = true });
    }

    private byte[]? LoadImage(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        try
        {
            if (url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                var comma = url.IndexOf(',');
                return comma > 0 && url[..comma].EndsWith(";base64", StringComparison.OrdinalIgnoreCase)
                    ? Convert.FromBase64String(url[(comma + 1)..])
                    : null;
            }
            if (Uri.TryCreate(url, UriKind.Absolute, out var absolute) && !absolute.IsFile) return null;
            var path = absolute?.IsFile == true
                ? absolute.LocalPath
                : Path.Combine(_folder, Uri.UnescapeDataString(url.Split('?', '#')[0]).Replace('/', Path.DirectorySeparatorChar));
            return File.Exists(path) ? SharedFile.ReadAllBytes(path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>그림의 원래 크기(1/96인치). 화면 배율 정보가 있으면 그대로 따른다.</summary>
    private static Size? PixelSize(byte[] data)
    {
        try
        {
            var frame = BitmapDecoder.Create(new MemoryStream(data), BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
            return new Size(frame.PixelWidth, frame.PixelHeight);
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>HTML 덩어리는 그림 태그만 살리고 나머지는 태그를 걷어 낸 글자로 보여 준다.</summary>
    private void AddHtml(List<DocBlock> output, string html, int depth, CharStyle style)
    {
        if (html.TrimStart().StartsWith("<!--")) return;
        var paragraph = new DocParagraph(BodyParagraph with { Left = depth * ListIndent });
        foreach (Match match in ImageTag().Matches(html)) paragraph.Inlines.Add(Image(match.Groups[1].Value, "", style));
        var text = System.Net.WebUtility.HtmlDecode(AnyTag().Replace(BreakTag().Replace(html, "\n"), "")).Trim();
        foreach (var (line, index) in text.Split('\n').Select((l, i) => (l.Trim(), i)))
        {
            if (index > 0) paragraph.Inlines.Add(new DocLineBreak());
            if (line.Length > 0) paragraph.Inlines.Add(new DocText(line, style));
        }
        if (paragraph.Inlines.Count > 0) output.Add(paragraph);
    }

    [GeneratedRegex(@"<br\s*/?>", RegexOptions.IgnoreCase)]
    private static partial Regex BreakTag();

    [GeneratedRegex(@"<img\b[^>]*\bsrc\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex ImageTag();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex AnyTag();
}
