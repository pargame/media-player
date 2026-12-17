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

    /// <summary>글과 겹쳐 그리는 개체와, 본문에서 그 개체가 붙은 자리를 알려 주는 표시.</summary>
    public sealed record Overlay(FrameworkElement Marker, DocFloat Float);

    // 만드는 동안 글과 겹쳐 그리는 개체를 모으는 곳. 문서마다 스레드가 따로 있으므로 스레드별로 둔다.
    [ThreadStatic] private static List<Overlay>? _overlays;

    // 표 칸·글상자·띄운 개체 안을 만드는 중인지. 그 안에서는 쪽 기준으로 띄울 수 없어 글 옆에 붙인다.
    [ThreadStatic] private static int _nested;

    /// <summary>
    /// 구역 하나를 FlowDocument로 만든다. overlays를 주면 글과 겹쳐 그리는 개체는 흐름에 넣지 않고 자리 표시만 남긴 채
    /// 그 목록에 모은다. 쪽을 그릴 때 표시가 놓인 쪽과 자리를 찾아 그 위나 아래에 그린다.
    /// </summary>
    public static FlowDocument Build(DocSection section, List<Overlay>? overlays = null)
    {
        _overlays = overlays;
        try
        {
            return BuildSection(section);
        }
        finally
        {
            _overlays = null;
        }
    }

    private static FlowDocument NewDocument(double width, double height, Thickness padding) => new()
    {
        PageWidth = width,
        PageHeight = height,
        PagePadding = padding,
        ColumnWidth = double.MaxValue,
        ColumnGap = 0,
        Background = Brushes.Transparent,
        Foreground = Brushes.Black,
        FontFamily = new FontFamily(SansFallback),
        FontSize = CharStyle.Default.Size,
        TextAlignment = TextAlignment.Justify,
        IsHyphenationEnabled = false,
    };

    private static FlowDocument BuildSection(DocSection section)
    {
        var page = section.Page;
        var document = NewDocument(page.Width, page.Height, page.Padding);
        var contentWidth = ContentWidth(section);
        if (section.Columns > 1)
        {
            document.ColumnGap = Math.Max(0, section.ColumnGap);
            document.ColumnWidth = contentWidth;
            document.IsColumnWidthFlexible = false;
            document.ColumnRuleWidth = 0;
        }
        foreach (var block in section.Blocks) document.Blocks.Add(ToBlock(block, contentWidth));
        if (document.Blocks.Count == 0) document.Blocks.Add(new Paragraph());
        return document;
    }

    /// <summary>구역의 블록 몇 개를 Build와 같은 폭으로 만든다. 블록 하나가 FlowDocument 블록 하나가 된다.</summary>
    public static List<Block> BuildBlocks(DocSection section, IEnumerable<DocBlock> blocks)
    {
        var width = ContentWidth(section);
        return blocks.Select(block => ToBlock(block, width)).ToList();
    }

    /// <summary>본문(다단이면 단 하나)의 폭.</summary>
    private static double ContentWidth(DocSection section)
    {
        var page = section.Page;
        var width = Math.Max(50, page.Width - page.Padding.Left - page.Padding.Right);
        if (section.Columns <= 1) return width;
        var gap = Math.Max(0, section.ColumnGap);
        // 딱 맞는 폭을 주면 반올림 때문에 단이 하나 줄어드는 일이 있어 조금 덜어 낸다.
        return Math.Max(30, (width - gap * (section.Columns - 1)) / section.Columns - 0.5);
    }

    /// <summary>
    /// 블록이 그려질 모양을 글로 적은 것. 둘이 같으면 같은 블록으로 그려지므로, 미리보기를 고칠 때 바뀐 블록만 가려내는 데 쓴다.
    /// 그림은 내용 대신 크기만 견준다.
    /// </summary>
    public static string Key(DocBlock block)
    {
        var key = new System.Text.StringBuilder();
        Append(block);
        return key.ToString();

        void Append(object? item)
        {
            switch (item)
            {
                case null:
                    key.Append('∅');
                    break;
                case DocParagraph paragraph:
                    key.Append("P(").Append(paragraph.Style).Append(paragraph.PageBreakBefore);
                    foreach (var inline in paragraph.Inlines) Append(inline);
                    key.Append(')');
                    break;
                case DocText text:
                    key.Append("T(").Append(text.Style).Append('|').Append(text.Text).Append(')');
                    break;
                case DocImage image:
                    key.Append("I(").Append(image.Data?.Length).Append(',').Append(image.Width).Append(',').Append(image.Height).Append(')');
                    break;
                case DocTable table:
                    key.Append("Tb(").AppendJoin(',', table.ColumnWidths);
                    foreach (var cell in table.Rows.SelectMany(r => r))
                    {
                        key.Append("C(").Append(cell.Column).Append(',').Append(cell.Row).Append(',').Append(cell.ColumnSpan).Append(',').Append(cell.RowSpan)
                            .Append(',').Append(cell.Width).Append(',').Append(cell.Height).Append(',').Append(cell.VerticalAlign).Append(',').Append(cell.Padding)
                            .Append(',').Append(cell.Border);
                        foreach (var inner in cell.Blocks) Append(inner);
                        key.Append(')');
                    }
                    foreach (var inner in table.Caption) Append(inner);
                    key.Append(')');
                    break;
                case DocBox box:
                    key.Append("B(").Append(box.Border).Append(box.Padding);
                    foreach (var inner in box.Blocks) Append(inner);
                    key.Append(')');
                    break;
                case DocRule rule:
                    key.Append("R(").Append(rule.Full).Append(')');
                    break;
                case DocPageNumber number:
                    key.Append("N(").Append(number.Style).Append(number.Shape).Append(')');
                    break;
                case DocFloat floating:
                    key.Append("F(").Append(floating.Placement);
                    Append(floating.Block);
                    Append(floating.Image);
                    key.Append(')');
                    break;
                default:
                    key.Append(item.GetType().Name);
                    break;
            }
        }
    }

    // 머리말·꼬리말을 그리는 동안의 쪽 번호. 문서마다 스레드가 따로 있으므로 스레드별로 둔다.
    [ThreadStatic] private static int _pageNumber;

    /// <summary>머리말·꼬리말 한 칸. 본문과 같은 좌우 여백에, 높이는 머리말·꼬리말 영역만큼이다.</summary>
    public static FlowDocument BuildArea(DocArea area, PageSetup page, double height, int pageNumber, List<Overlay> overlays)
    {
        _pageNumber = pageNumber;
        _overlays = overlays;
        try
        {
            var document = NewDocument(page.Width, height, new Thickness(page.Padding.Left, 0, page.Padding.Right, 0));
            document.TextAlignment = TextAlignment.Left;
            var width = Math.Max(50, page.Width - page.Padding.Left - page.Padding.Right);
            foreach (var block in area.Blocks) document.Blocks.Add(ToBlock(block, width));
            return document;
        }
        finally
        {
            _pageNumber = 0;
            _overlays = null;
        }
    }

    /// <summary>
    /// 띄운 개체의 왼쪽 위 자리. anchor는 개체가 붙은 글자 자리로, 문단 기준일 때 문단 위쪽 끝으로 쓴다.
    /// 쪽·단 기준은 본문 영역을, 종이 기준은 종이 끝을 잰다.
    /// </summary>
    public static Point Locate(ObjectPlacement placement, Point anchor, PageSetup page)
    {
        double left = page.Padding.Left, right = page.Width - page.Padding.Right;
        double top = page.Padding.Top, bottom = page.Height - page.Padding.Bottom;
        var x = placement.Horizontal == ObjectBase.Paper
            ? Along(0, page.Width, placement.HorizontalAlign, placement.HorizontalOffset, placement.Width)
            : Along(left, right, placement.HorizontalAlign, placement.HorizontalOffset, placement.Width);
        var y = placement.Vertical switch
        {
            ObjectBase.Paper => Along(0, page.Height, placement.VerticalAlign, placement.VerticalOffset, placement.Height),
            ObjectBase.Paragraph => anchor.Y + placement.VerticalOffset,
            _ => Along(top, bottom, placement.VerticalAlign, placement.VerticalOffset, placement.Height),
        };
        return new Point(x, y);

        // 오프셋은 맞춘 끝에서 안쪽으로 잰다. 가운데 맞춤은 가운데에서 오른쪽·아래로 잰다.
        static double Along(double start, double end, ObjectAlign align, double offset, double size) => align switch
        {
            ObjectAlign.Center => (start + end - size) / 2 + offset,
            ObjectAlign.End => end - size - offset,
            _ => start + offset,
        };
    }

    /// <summary>글과 겹쳐 그리는 개체 하나를 at 자리에 제 크기로 그린다. UI 스레드(STA)에서만 불러야 한다.</summary>
    public static void DrawOverlay(DrawingContext dc, DocFloat item, Point at, double scale)
    {
        var rect = new Rect(at, new Size(Math.Max(1, item.Placement.Width), Math.Max(1, item.Placement.Height)));
        if (item.Image is { } image)
        {
            if (image.Data is { } data && TryDecode(data) is { } bitmap) dc.DrawImage(bitmap, rect);
            else dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xEE, 0xEE, 0xEE)), new Pen(Brushes.LightGray, 0.5), rect);
            return;
        }
        if (item.Block is null) return;
        var padding = new Thickness(0);
        if (item.Block is DocBox box)
        {
            var (border, thickness, fill) = BoxLook(box);
            if (fill is not null) dc.DrawRectangle(fill, null, rect);
            // 변마다 굵기가 다를 수 있어 네 변을 따로 칠한다.
            dc.DrawRectangle(border, null, new Rect(rect.Left, rect.Top, rect.Width, thickness.Top));
            dc.DrawRectangle(border, null, new Rect(rect.Left, rect.Bottom - thickness.Bottom, rect.Width, thickness.Bottom));
            dc.DrawRectangle(border, null, new Rect(rect.Left, rect.Top, thickness.Left, rect.Height));
            dc.DrawRectangle(border, null, new Rect(rect.Right - thickness.Right, rect.Top, thickness.Right, rect.Height));
            padding = box.Padding;
        }
        var document = NewDocument(rect.Width, rect.Height, padding);
        document.TextAlignment = TextAlignment.Left;
        var width = Math.Max(20, rect.Width - padding.Left - padding.Right);
        _nested++;
        try
        {
            if (item.Block is DocBox content) foreach (var block in content.Blocks) document.Blocks.Add(ToBlock(block, width));
            else document.Blocks.Add(ToBlock(item.Block, width));
        }
        finally
        {
            _nested--;
        }
        var paginator = ((IDocumentPaginatorSource)document).DocumentPaginator;
        paginator.PageSize = rect.Size;
        using var page = paginator.GetPage(0);
        var picture = new RenderTargetBitmap(
            Math.Max(1, (int)Math.Round(rect.Width * scale)), Math.Max(1, (int)Math.Round(rect.Height * scale)),
            96 * scale, 96 * scale, PixelFormats.Pbgra32);
        picture.Render(page.Visual);
        picture.Freeze();
        dc.DrawImage(picture, rect);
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
                case DocFloat { Placement.Overlaps: true } item when _overlays is { } overlays:
                {
                    // 크기 없는 표시만 줄 위쪽에 남겨, 쪽을 그릴 때 이 표시가 놓인 쪽과 높이를 찾는다.
                    var marker = new FrameworkElement();
                    overlays.Add(new Overlay(marker, item));
                    paragraph.Inlines.Add(new InlineUIContainer(marker) { BaselineAlignment = BaselineAlignment.Top });
                    break;
                }
                case DocFloat item:
                    paragraph.Inlines.Add(ToAnchored(item));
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
                AddNested(cell.Blocks, sourceCell.Blocks, cellWidth);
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
        var (border, thickness, fill) = BoxLook(box);
        var section = new Section
        {
            BorderBrush = border,
            BorderThickness = thickness,
            Background = fill,
            Padding = box.Padding,
            Margin = new Thickness(0, 4, 0, 4),
        };
        AddNested(section.Blocks, box.Blocks, width - box.Padding.Left - box.Padding.Right);
        return section;
    }

    /// <summary>글상자의 테두리 붓·굵기와 바탕. 테두리를 정하지 않은 글상자는 회색 얇은 테두리를 두른다.</summary>
    private static (Brush Border, Thickness Thickness, Brush? Fill) BoxLook(DocBox box)
    {
        if (box.Border is not { } border) return (Brushes.Gray, new Thickness(0.75), null);
        var lines = new[] { border.Left, border.Top, border.Right, border.Bottom };
        return (Brush(lines.FirstOrDefault(l => l.Width > 0)?.Color ?? 0xFF000000),
            new Thickness(border.Left.Width, border.Top.Width, border.Right.Width, border.Bottom.Width),
            border.Fill is { } fill ? Brush(fill) : null);
    }

    private static void AddNested(BlockCollection target, IEnumerable<DocBlock> blocks, double width)
    {
        _nested++;
        try
        {
            foreach (var block in blocks) target.Add(ToBlock(block, Math.Max(20, width)));
        }
        finally
        {
            _nested--;
        }
    }

    /// <summary>
    /// 글이 피해 흐르는 띄운 개체. 본문에서는 쪽·문단을 기준으로 자리를 잡는 Figure로, 표 칸·글상자 안에서는
    /// WPF가 Figure를 받지 않으므로 같은 쪽 끝에 붙는 Floater로 만든다. Figure는 쪽을 넘어 나뉘지 않는다.
    /// </summary>
    private static AnchoredBlock ToAnchored(DocFloat item)
    {
        var placement = item.Placement;
        AnchoredBlock anchored;
        if (_nested > 0)
        {
            anchored = new Floater
            {
                Width = placement.Width,
                HorizontalAlignment = placement.HorizontalAlign switch
                {
                    ObjectAlign.Center => HorizontalAlignment.Center,
                    ObjectAlign.End => HorizontalAlignment.Right,
                    _ => HorizontalAlignment.Left,
                },
            };
        }
        else
        {
            var horizontal = placement.Horizontal switch { ObjectBase.Paper => 0, ObjectBase.Page => 1, _ => 2 };
            var vertical = placement.Vertical switch { ObjectBase.Paper => 0, ObjectBase.Paragraph => 2, _ => 1 };
            anchored = new Figure
            {
                Width = new FigureLength(placement.Width),
                Height = new FigureLength(placement.Height),
                // 맞춤 세 가지(왼·가운데·오른쪽)가 기준 세 가지(종이, 본문, 단) 순서로 놓인 열거형이다.
                HorizontalAnchor = (FigureHorizontalAnchor)(horizontal * 3 + (int)placement.HorizontalAlign),
                HorizontalOffset = placement.HorizontalAlign == ObjectAlign.End ? -placement.HorizontalOffset : placement.HorizontalOffset,
                VerticalAnchor = vertical == 2 ? FigureVerticalAnchor.ParagraphTop : (FigureVerticalAnchor)(vertical * 3 + (int)placement.VerticalAlign),
                VerticalOffset = vertical != 2 && placement.VerticalAlign == ObjectAlign.End ? -placement.VerticalOffset : placement.VerticalOffset,
                WrapDirection = placement.Wrap == ObjectWrap.TopAndBottom ? WrapDirection.None : WrapDirection.Both,
                CanDelayPlacement = false,
            };
        }
        anchored.Margin = new Thickness(0);
        anchored.Padding = new Thickness(0);
        var width = placement.Width;
        switch (item.Block)
        {
            case DocBox box:
                var (border, thickness, fill) = BoxLook(box);
                anchored.BorderBrush = border;
                anchored.BorderThickness = thickness;
                anchored.Background = fill;
                anchored.Padding = box.Padding;
                AddNested(anchored.Blocks, box.Blocks, width - box.Padding.Left - box.Padding.Right);
                break;
            case { } block:
                AddNested(anchored.Blocks, [block], width);
                break;
            default:
                if (item.Image is { } image)
                    anchored.Blocks.Add(new BlockUIContainer(ToImage(new DocImage(image.Data, placement.Width, placement.Height), width)));
                break;
        }
        return anchored;
    }

    private static SolidColorBrush Brush(uint argb)
    {
        var brush = new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
        brush.Freeze();
        return brush;
    }
}
