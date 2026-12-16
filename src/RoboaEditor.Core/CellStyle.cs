namespace RoboaEditor.Core;

public enum CellAlign { General, Left, Center, Right }

public enum CellVertical { Bottom, Center, Top }

public enum CellLine { None, Thin, Medium, Thick, Dashed, Double }

/// <summary>칸 한쪽의 테두리. 색이 null이면 자동(검정)이다.</summary>
public readonly record struct CellEdge(CellLine Line, string? Color = null);

/// <summary>네모 범위. 0부터 센다.</summary>
public readonly record struct CellRange(int Top, int Left, int Rows, int Columns)
{
    public int Bottom => Top + Rows - 1;
    public int Right => Left + Columns - 1;

    public bool Contains(int row, int column) => row >= Top && row <= Bottom && column >= Left && column <= Right;

    public bool Overlaps(CellRange other) => Top <= other.Bottom && other.Top <= Bottom && Left <= other.Right && other.Left <= Right;

    public IEnumerable<(int Row, int Column)> Cells()
    {
        for (var r = Top; r <= Bottom; r++)
            for (var c = Left; c <= Right; c++) yield return (r, c);
    }
}

/// <summary>칸 하나의 서식. 색은 "#RRGGBB"이고 null이면 자동(글자)이나 채우지 않음(바탕)이다. 같은 서식은 같은 객체를 나눠 쓴다.</summary>
public sealed record CellStyle
{
    public static CellStyle Default { get; } = new();

    /// <summary>글꼴 이름과 크기(pt). null이면 통합 문서의 기본 글꼴이다.</summary>
    public string? Font { get; init; }
    public double? Size { get; init; }
    public bool Bold { get; init; }
    public bool Italic { get; init; }
    public bool Underline { get; init; }
    public bool Strike { get; init; }
    public string? Color { get; init; }
    public string? Fill { get; init; }
    public CellAlign Align { get; init; }
    public CellVertical Vertical { get; init; }
    public bool Wrap { get; init; }
    /// <summary>엑셀의 표시 형식 글자("#,##0" 등). 빈 글자면 일반이다.</summary>
    public string NumberFormat { get; init; } = "";
    public CellEdge Left { get; init; }
    public CellEdge Top { get; init; }
    public CellEdge Right { get; init; }
    public CellEdge Bottom { get; init; }
}

/// <summary>서식에서 바꿀 것만 담는다. null인 것은 그대로 둔다. 글꼴과 색은 빈 글자를 주면 자동으로, 크기는 0을 주면 기본으로 돌린다.</summary>
public sealed record CellStyleChange
{
    /// <summary>서식을 모두 지우고 나서 나머지를 바꾼다.</summary>
    public bool Clear { get; init; }
    public string? Font { get; init; }
    public double? Size { get; init; }
    public bool? Bold { get; init; }
    public bool? Italic { get; init; }
    public bool? Underline { get; init; }
    public bool? Strike { get; init; }
    public string? Color { get; init; }
    public string? Fill { get; init; }
    public CellAlign? Align { get; init; }
    public CellVertical? Vertical { get; init; }
    public bool? Wrap { get; init; }
    public string? NumberFormat { get; init; }
    public CellEdge? Left { get; init; }
    public CellEdge? Top { get; init; }
    public CellEdge? Right { get; init; }
    public CellEdge? Bottom { get; init; }

    /// <summary>다른 서식은 남기지 않고 style과 똑같이 만드는 변경.</summary>
    public static CellStyleChange Exactly(CellStyle style) => new()
    {
        Clear = true,
        Font = style.Font,
        Size = style.Size,
        Bold = style.Bold,
        Italic = style.Italic,
        Underline = style.Underline,
        Strike = style.Strike,
        Color = style.Color,
        Fill = style.Fill,
        Align = style.Align,
        Vertical = style.Vertical,
        Wrap = style.Wrap,
        NumberFormat = style.NumberFormat,
        Left = style.Left,
        Top = style.Top,
        Right = style.Right,
        Bottom = style.Bottom,
    };

    public CellStyle On(CellStyle style)
    {
        if (Clear) style = CellStyle.Default;
        static string? Text(string? change, string? now) => change is null ? now : change.Length == 0 ? null : change;
        return style with
        {
            Font = Text(Font, style.Font),
            Size = Size is { } size ? size > 0 ? size : null : style.Size,
            Bold = Bold ?? style.Bold,
            Italic = Italic ?? style.Italic,
            Underline = Underline ?? style.Underline,
            Strike = Strike ?? style.Strike,
            Color = Text(Color, style.Color),
            Fill = Text(Fill, style.Fill),
            Align = Align ?? style.Align,
            Vertical = Vertical ?? style.Vertical,
            Wrap = Wrap ?? style.Wrap,
            NumberFormat = NumberFormat ?? style.NumberFormat,
            Left = Left ?? style.Left,
            Top = Top ?? style.Top,
            Right = Right ?? style.Right,
            Bottom = Bottom ?? style.Bottom,
        };
    }
}
