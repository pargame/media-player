using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RoboaEditor.Plugin.Documents;

/// <summary>
/// 공통 모델을 WPF FlowDocument로 옮긴다. 쪽 나누기와 줄 바꿈은 WPF가 하므로
/// 원래 프로그램(한글, Word)과 쪽 경계·줄 바꿈 위치가 다를 수 있다. UI 스레드(STA)에서만 불러야 한다.
/// </summary>
internal static class FlowBuilder
{
    // 한컴 글꼴은 대부분 설치돼 있지 않으므로, 이름을 보고 Windows 기본 한글 글꼴로 이어 받는다.
    private const string SerifFallback = "Batang, Malgun Gothic";
    private const string SansFallback = "Malgun Gothic";

    public static FlowDocument Build(DocSection section)
    {
        var page = section.Page;
        var document = new FlowDocument
        {
            PageWidth = page.Width,
            PageHeight = page.Height,
            PagePadding = page.Padding,
            ColumnWidth = double.MaxValue,
            ColumnGap = 0,
            Background = Brushes.Transparent,
            Foreground = Brushes.Black,
            FontFamily = new FontFamily(SansFallback),
            FontSize = CharStyle.Default.Size,
            TextAlignment = TextAlignment.Justify,
            IsHyphenationEnabled = false,
        };
        var contentWidth = Math.Max(50, page.Width - page.Padding.Left - page.Padding.Right);
        if (section.Columns > 1)
        {
            var gap = Math.Max(0, section.ColumnGap);
            // 딱 맞는 폭을 주면 반올림 때문에 단이 하나 줄어드는 일이 있어 조금 덜어 낸다.
            contentWidth = Math.Max(30, (contentWidth - gap * (section.Columns - 1)) / section.Columns - 0.5);
            document.ColumnGap = gap;
            document.ColumnWidth = contentWidth;
            document.IsColumnWidthFlexible = false;
            document.ColumnRuleWidth = 0;
        }
        foreach (var block in section.Blocks) document.Blocks.Add(ToBlock(block, contentWidth));
        if (document.Blocks.Count == 0) document.Blocks.Add(new Paragraph());
        return document;
    }

    // 머리말·꼬리말을 그리는 동안의 쪽 번호. 문서마다 스레드가 따로 있으므로 스레드별로 둔다.
    [ThreadStatic] private static int _pageNumber;

    /// <summary>머리말·꼬리말 한 칸. 본문과 같은 좌우 여백에, 높이는 머리말·꼬리말 영역만큼이다.</summary>
    public static FlowDocument BuildArea(DocArea area, PageSetup page, double height, int pageNumber)
    {
        _pageNumber = pageNumber;
        try
        {
            var document = new FlowDocument
            {
                PageWidth = page.Width,
                PageHeight = height,
                PagePadding = new Thickness(page.Padding.Left, 0, page.Padding.Right, 0),
                ColumnWidth = double.MaxValue,
                Background = Brushes.Transparent,
                Foreground = Brushes.Black,
                FontFamily = new FontFamily(SansFallback),
                FontSize = CharStyle.Default.Size,
                IsHyphenationEnabled = false,
            };
            var width = Math.Max(50, page.Width - page.Padding.Left - page.Padding.Right);
            foreach (var block in area.Blocks) document.Blocks.Add(ToBlock(block, width));
            return document;
        }
        finally
        {
            _pageNumber = 0;
        }
    }

    /// <summary>쪽 번호 넣기로 찍는 번호 글자.</summary>
    public static FormattedText PageNumberText(string text, double pixelsPerDip) =>
        new(text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily(SansFallback), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            CharStyle.Default.Size, Brushes.Black, pixelsPerDip);

    private static Block ToBlock(DocBlock block, double width) => block switch
    {
        DocRule rule => new Paragraph
        {
            Margin = rule.Full ? new Thickness(0, 8, 0, 8) : new Thickness(0, 12, width * 2 / 3, 4),
            BorderBrush = rule.Full ? Brushes.LightGray : Brushes.Black,
            BorderThickness = new Thickness(0, rule.Full ? 1 : 0.75, 0, 0),
            FontSize = 1,
            LineHeight = 1,
        },
        DocParagraph paragraph => ToParagraph(paragraph, width),
        DocTable table => ToTable(table, width),
        DocBox box => ToBox(box, width),
        _ => new Paragraph(),
    };

    private static Paragraph ToParagraph(DocParagraph source, double width)
    {
        var style = source.Style;
        var paragraph = new Paragraph
        {
            // WPF는 음수 여백을 받지 않는다. 한글에서 왼쪽으로 내민 문단은 본문 왼쪽 끝에 붙인다.
            Margin = new Thickness(Math.Max(0, style.Left + Math.Max(0, -style.Indent)), Math.Max(0, style.Before),
                Math.Max(0, style.Right), Math.Max(0, style.After)),
            TextIndent = style.Indent,
            TextAlignment = style.Align switch
            {
                TextAlign.Left => TextAlignment.Left,
                TextAlign.Right => TextAlignment.Right,
                TextAlign.Center => TextAlignment.Center,
                _ => TextAlignment.Justify,
            },
            BreakPageBefore = source.PageBreakBefore,
        };

        var sizes = source.Inlines.OfType<DocText>().Select(t => t.Style.Size).DefaultIfEmpty(CharStyle.Default.Size);
        var fontSize = sizes.Max();
        // 한글의 줄 간격 퍼센트는 글자 크기에 대한 비율이다.
        var lineHeight = style.LineKind switch
        {
            LineSpacingKind.Fixed => style.LineValue,
            LineSpacingKind.Minimum => Math.Max(style.LineValue, fontSize * 1.2),
            _ => fontSize * style.LineValue / 100,
        };
        if (lineHeight > 1)
        {
            paragraph.LineHeight = lineHeight;
            paragraph.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        }

        foreach (var inline in source.Inlines)
        {
            switch (inline)
            {
                case DocText text:
                    paragraph.Inlines.Add(ToRun(text));
                    break;
                case DocLineBreak:
                    paragraph.Inlines.Add(new LineBreak());
                    break;
                case DocPageNumber number:
                    if (_pageNumber > 0) paragraph.Inlines.Add(ToRun(new DocText(Numberer.Format(_pageNumber, number.Shape), number.Style)));
                    break;
                case DocImage image:
                    paragraph.Inlines.Add(new InlineUIContainer(ToImage(image, width)) { BaselineAlignment = BaselineAlignment.Bottom });
                    break;
            }
        }
        // 그림만 있는 줄은 그림 높이만큼 늘어나야 하므로 고정 줄 높이를 풀어 둔다.
        if (source.Inlines.Any(i => i is DocImage)) paragraph.ClearValue(Block.LineHeightProperty);
        return paragraph;
    }

    private static Run ToRun(DocText text)
    {
        var style = text.Style;
        // 빈 문단도 글자 크기만큼 한 줄을 차지하도록, 비어 있으면 폭 없는 공백을 넣는다.
        var run = new Run(text.Text.Length == 0 ? "​" : text.Text)
        {
            FontFamily = new FontFamily(FontList(style)),
            FontSize = Math.Max(1, style.Size),
            Foreground = Brush(style.Color),
        };
        if (style.Bold) run.FontWeight = FontWeights.Bold;
        if (style.Background is { } background) run.Background = Brush(background);
        if (style.Italic) run.FontStyle = FontStyles.Italic;
        if (style.Underline || style.Strike)
        {
            var decorations = new TextDecorationCollection();
            if (style.Underline) decorations.Add(TextDecorations.Underline);
            if (style.Strike) decorations.Add(TextDecorations.Strikethrough);
            run.TextDecorations = decorations;
        }
        if (style.Script != 0)
        {
            run.BaselineAlignment = style.Script > 0 ? BaselineAlignment.Superscript : BaselineAlignment.Subscript;
            run.FontSize = Math.Max(1, style.Size * 0.7);
        }
        return run;
    }

    /// <summary>영문 글꼴을 앞에 두면 한글은 WPF가 다음 글꼴에서 찾는다.</summary>
    private static string FontList(CharStyle style)
    {
        var names = new[] { style.LatinFont, style.HangulFont }.Where(n => !string.IsNullOrWhiteSpace(n) && !n.Contains(',')).Distinct().ToList();
        var serif = names.Any(n => n.Contains("명조") || n.Contains("바탕") || n.Contains("궁서") || n.Contains("Batang") ||
                                   n.Contains("Myeongjo") || n.Contains("Serif") && !n.Contains("Sans"));
        names.Add(serif ? SerifFallback : SansFallback);
        return string.Join(", ", names);
    }

    private static FrameworkElement ToImage(DocImage image, double maxWidth)
    {
        var width = image.Width > 0 ? image.Width : 100;
        var height = image.Height > 0 ? image.Height : 100;
        if (width > maxWidth)
        {
            height *= maxWidth / width;
            width = maxWidth;
        }
        if (image.Data is { } data && TryDecode(data) is { } bitmap)
            return new Image { Source = bitmap, Width = width, Height = height, Stretch = Stretch.Fill };
        // WMF처럼 WPF가 그리지 못하는 그림은 자리만 표시한다.
        return new Border
        {
            Width = width,
            Height = height,
            Background = new SolidColorBrush(Color.FromRgb(0xEE, 0xEE, 0xEE)),
            BorderBrush = Brushes.LightGray,
            BorderThickness = new Thickness(0.5),
        };
    }

    private static BitmapSource? TryDecode(byte[] data)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = new MemoryStream(data);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    private static Block ToTable(DocTable source, double width)
    {
        var table = new Table { CellSpacing = 0, Margin = new Thickness(0, 2, 0, 2) };
        foreach (var column in source.ColumnWidths) table.Columns.Add(new TableColumn { Width = new GridLength(column) });
        var group = new TableRowGroup();
        foreach (var sourceRow in source.Rows)
        {
            var row = new TableRow();
            foreach (var sourceCell in sourceRow)
            {
                var cellWidth = sourceCell.Width - sourceCell.Padding.Left - sourceCell.Padding.Right;
                var cell = new TableCell
                {
                    ColumnSpan = sourceCell.ColumnSpan,
                    RowSpan = sourceCell.RowSpan,
                    Padding = CellPadding(sourceCell),
                };
                ApplyBorder(cell, sourceCell.Border);
                foreach (var block in sourceCell.Blocks) cell.Blocks.Add(ToBlock(block, Math.Max(20, cellWidth)));
                if (cell.Blocks.Count == 0) cell.Blocks.Add(new Paragraph());
                row.Cells.Add(cell);
            }
            group.Rows.Add(row);
        }
        table.RowGroups.Add(group);
        if (source.Caption.Count == 0) return table;

        var section = new Section();
        section.Blocks.Add(table);
        foreach (var block in source.Caption) section.Blocks.Add(ToBlock(block, width));
        return section;
    }

    // 맞닿은 셀이 같은 선을 한 번씩 그리므로, 선마다 절반 굵기로 그려 두 겹이 한 선 굵기가 되게 한다.
    private static void ApplyBorder(TableCell cell, BorderFill border)
    {
        var lines = new[] { border.Left, border.Top, border.Right, border.Bottom };
        var color = lines.FirstOrDefault(l => l.Width > 0)?.Color ?? 0xFF000000;
        cell.BorderBrush = Brush(color);
        cell.BorderThickness = new Thickness(border.Left.Width / 2, border.Top.Width / 2, border.Right.Width / 2, border.Bottom.Width / 2);
        if (border.Fill is { } fill) cell.Background = Brush(fill);
    }

    /// <summary>쪽 배경 붓. 그림이 있으면 쪽 전체에 늘려 깔고, 아니면 채우기 색을 쓴다.</summary>
    public static Brush PageBackground(BorderFill? fill)
    {
        Brush brush = Brushes.Transparent;
        if (fill?.Image is { } data && TryDecode(data) is { } image) brush = new ImageBrush(image) { Stretch = Stretch.Fill };
        else if (fill?.Fill is { } color) brush = Brush(color);
        if (brush.CanFreeze) brush.Freeze();
        return brush;
    }

    /// <summary>
    /// 한글은 셀 높이를 정해 두고 글을 위·가운데·아래로 놓는다. WPF 표에는 행 높이가 없으므로
    /// 글이 차지할 높이를 어림해서 남는 만큼 안쪽 여백으로 채운다.
    /// </summary>
    private static Thickness CellPadding(DocCell cell)
    {
        var padding = cell.Padding;
        var width = Math.Max(20, cell.Width - padding.Left - padding.Right);
        var content = cell.Blocks.Sum(b => EstimateHeight(b, width));
        var extra = cell.Height - padding.Top - padding.Bottom - content;
        if (extra <= 1 || cell.Blocks.Any(b => b is not DocParagraph)) return padding;
        return cell.VerticalAlign switch
        {
            VerticalAlign.Center => new Thickness(padding.Left, padding.Top + extra / 2, padding.Right, padding.Bottom + extra / 2),
            VerticalAlign.Bottom => new Thickness(padding.Left, padding.Top + extra, padding.Right, padding.Bottom),
            _ => new Thickness(padding.Left, padding.Top, padding.Right, padding.Bottom + extra),
        };
    }

    // 글자 폭을 평균 0.8em으로 보고 줄 수를 센다. 정확할 필요는 없고 빈 칸을 메우는 데만 쓴다.
    private static double EstimateHeight(DocBlock block, double width)
    {
        if (block is not DocParagraph paragraph) return 0;
        var size = paragraph.Inlines.OfType<DocText>().Select(t => t.Style.Size).DefaultIfEmpty(CharStyle.Default.Size).Max();
        var textWidth = paragraph.Inlines.OfType<DocText>().Sum(t => t.Text.Length * t.Style.Size * 0.8);
        var lines = Math.Max(1, Math.Ceiling(textWidth / width)) + paragraph.Inlines.Count(i => i is DocLineBreak);
        var style = paragraph.Style;
        var lineHeight = style.LineKind == LineSpacingKind.Percent ? size * style.LineValue / 100 : Math.Max(style.LineValue, size * 1.2);
        return lines * lineHeight + style.Before + style.After;
    }

    private static Block ToBox(DocBox box, double width)
    {
        var section = new Section
        {
            BorderBrush = Brushes.Gray,
            BorderThickness = new Thickness(0.75),
            Padding = box.Padding,
            Margin = new Thickness(0, 4, 0, 4),
        };
        if (box.Border is { } border)
        {
            var lines = new[] { border.Left, border.Top, border.Right, border.Bottom };
            section.BorderBrush = Brush(lines.FirstOrDefault(l => l.Width > 0)?.Color ?? 0xFF000000);
            section.BorderThickness = new Thickness(border.Left.Width, border.Top.Width, border.Right.Width, border.Bottom.Width);
            if (border.Fill is { } fill) section.Background = Brush(fill);
        }
        foreach (var block in box.Blocks) section.Blocks.Add(ToBlock(block, width - box.Padding.Left - box.Padding.Right));
        return section;
    }

    private static SolidColorBrush Brush(uint argb)
    {
        var brush = new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
        brush.Freeze();
        return brush;
    }
}
