using System.Windows;

namespace RoboaEditor.Plugin.Documents;

// 한글·Word·마크다운 문서를 읽어 담는 공통 모델. 길이 단위는 모두 WPF와 같은 1/96인치다.

/// <summary>
/// Padding은 본문 여백(머리말·꼬리말 높이 포함)이고, HeaderTop·FooterBottom은 종이 끝에서 머리말 위·꼬리말 아래까지 거리다.
/// </summary>
internal sealed record PageSetup(double Width, double Height, Thickness Padding, double HeaderTop = 0, double FooterBottom = 0)
{
    /// <summary>A4, 한글 기본 여백.</summary>
    public static readonly PageSetup Default = new(794, 1123, new Thickness(113, 113, 113, 113));
}

internal sealed class DocSection(PageSetup page)
{
    public PageSetup Page { get; set; } = page;

    /// <summary>쪽 전체에 까는 배경. 쪽 테두리/배경의 채우기에서 온다.</summary>
    public BorderFill? Background { get; set; }

    /// <summary>다단 수와 단 사이 간격. 구역 안에서 단 설정이 바뀌어도 처음 것만 쓴다.</summary>
    public int Columns { get; set; }
    public double ColumnGap { get; set; }
    public List<DocBlock> Blocks { get; } = [];

    /// <summary>머리말·꼬리말. 구역에 없으면 앞 구역 것을 이어 쓴다.</summary>
    public List<DocArea> Areas { get; set; } = [];

    public PageNumberSetup? PageNumber { get; set; }

    /// <summary>각주는 쪽 아래 대신 구역 끝에 모아 둔다.</summary>
    public List<DocBlock> Footnotes { get; } = [];
}

internal enum PageParity { Both, Even, Odd }

internal sealed class DocArea(bool isHeader, PageParity parity)
{
    public bool IsHeader { get; } = isHeader;
    public PageParity Parity { get; } = parity;
    public List<DocBlock> Blocks { get; } = [];
}

/// <summary>가로줄. 기본은 각주 앞에 긋는 짧은 줄이고, Full이면 본문 폭 전체에 긋는다.</summary>
internal sealed class DocRule : DocBlock
{
    public bool Full { get; init; }
}

internal abstract class DocBlock;

internal enum TextAlign { Justify, Left, Right, Center }

internal enum LineSpacingKind { Percent, Fixed, Minimum }

internal sealed record ParaStyle(
    TextAlign Align, double Left, double Right, double Indent, double Before, double After,
    LineSpacingKind LineKind, double LineValue,
    HeadKind Head = HeadKind.None, int HeadId = 0, int HeadLevel = 0)
{
    public static readonly ParaStyle Default = new(TextAlign.Justify, 0, 0, 0, 0, 0, LineSpacingKind.Percent, 160);
}

internal sealed class DocParagraph(ParaStyle style) : DocBlock
{
    public ParaStyle Style { get; } = style;
    public List<DocInline> Inlines { get; } = [];
    public bool PageBreakBefore { get; set; }
}

internal abstract class DocInline;

internal sealed record CharStyle(
    string LatinFont, string HangulFont, double Size, bool Bold, bool Italic, bool Underline, bool Strike,
    uint Color, int Script, uint? Background = null)
{
    public static readonly CharStyle Default = new("", "", 13.333, false, false, false, false, 0xFF000000, 0);
}

internal sealed class DocText(string text, CharStyle style) : DocInline
{
    public string Text { get; } = text;
    public CharStyle Style { get; } = style;
}

internal sealed class DocLineBreak : DocInline;

/// <summary>머리말·꼬리말 속 쪽 번호. 쪽을 그릴 때 그 쪽 번호로 바뀐다.</summary>
internal sealed class DocPageNumber(CharStyle style, int shape) : DocInline
{
    public CharStyle Style { get; } = style;
    public int Shape { get; } = shape;
}

internal sealed class DocImage(byte[]? data, double width, double height) : DocInline
{
    public byte[]? Data { get; } = data;
    public double Width { get; } = width;
    public double Height { get; } = height;
}

/// <summary>Width가 0이면 선이 없다.</summary>
internal sealed record BorderLine(double Width, uint Color)
{
    public static readonly BorderLine None = new(0, 0);
}

internal sealed record BorderFill(BorderLine Left, BorderLine Right, BorderLine Top, BorderLine Bottom, uint? Fill, byte[]? Image = null)
{
    public static readonly BorderFill None = new(BorderLine.None, BorderLine.None, BorderLine.None, BorderLine.None, null);
}

internal enum VerticalAlign { Top, Center, Bottom }

internal sealed class DocTable : DocBlock
{
    public List<double> ColumnWidths { get; } = [];
    public List<List<DocCell>> Rows { get; } = [];
    public List<DocBlock> Caption { get; } = [];
}

internal sealed class DocCell
{
    public int Column { get; init; }
    public int Row { get; init; }
    public int ColumnSpan { get; init; } = 1;
    public int RowSpan { get; init; } = 1;
    public double Width { get; init; }
    public double Height { get; init; }
    public VerticalAlign VerticalAlign { get; init; }
    public Thickness Padding { get; init; }
    public BorderFill Border { get; init; } = BorderFill.None;
    public List<DocBlock> Blocks { get; } = [];
}

/// <summary>글상자처럼 테두리 안에 문단이 들어 있는 개체. 위치는 따르지 않고 본문 흐름에 놓는다.</summary>
internal sealed class DocBox : DocBlock
{
    public List<DocBlock> Blocks { get; } = [];

    /// <summary>테두리와 바탕. 없으면 회색 얇은 테두리를 두른다.</summary>
    public BorderFill? Border { get; init; }
    public Thickness Padding { get; init; } = new(6, 4, 6, 4);
}

internal static class Units
{
    /// <summary>HWPUNIT(1/7200인치)를 1/96인치로.</summary>
    public static double FromHwp(double value) => value / 75.0;

    /// <summary>1/100pt 글자 크기를 1/96인치로.</summary>
    public static double FromCentiPoint(double value) => value / 100.0 * 96 / 72;

    /// <summary>Word의 트윕(1/1440인치)을 1/96인치로.</summary>
    public static double FromTwip(double value) => value / 15.0;

    /// <summary>EMU(1/914400인치)를 1/96인치로.</summary>
    public static double FromEmu(double value) => value / 9525.0;

    /// <summary>mm를 1/96인치로.</summary>
    public static double FromMillimeter(double value) => value * 96 / 25.4;

    /// <summary>
    /// 표·셀을 열 너비로 맞춘다. 셀마다 (시작 열, 칸 수, 너비)를 알 때 열 경계 위치를 차례로 채워 열 너비를 구한다.
    /// </summary>
    public static List<double> ColumnWidths(int columns, IEnumerable<DocCell> cells)
    {
        var edges = new double?[columns + 1];
        edges[0] = 0;
        var list = cells.OrderBy(c => c.ColumnSpan).ToList();
        for (var changed = true; changed;)
        {
            changed = false;
            foreach (var cell in list)
            {
                var start = cell.Column;
                var end = Math.Min(columns, cell.Column + cell.ColumnSpan);
                if (start < 0 || start >= end) continue;
                if (edges[start] is { } s && edges[end] is null) { edges[end] = s + cell.Width; changed = true; }
                else if (edges[end] is { } e && edges[start] is null) { edges[start] = e - cell.Width; changed = true; }
            }
        }
        // 끝내 정해지지 않은 경계는 앞뒤 경계 사이에 고르게 놓는다.
        for (var i = 1; i <= columns; i++)
        {
            if (edges[i] is not null) continue;
            var next = i + 1;
            while (next <= columns && edges[next] is null) next++;
            var before = edges[i - 1] ?? 0;
            var after = next <= columns ? edges[next]!.Value : before + 50 * (next - i);
            edges[i] = before + (after - before) / (next - i + 1);
        }
        return Enumerable.Range(0, columns).Select(i => Math.Max(4, edges[i + 1]!.Value - edges[i]!.Value)).ToList();
    }
}
