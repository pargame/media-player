using ClosedXML.Excel;
using RoboaEditor.Core;

namespace RoboaEditor.Plugin.Excel;

/// <summary>통합 문서의 서식과 앱의 서식(CellStyle) 사이를 오간다. 앱이 다루지 않는 서식(무늬, 들여쓰기 등)은 바꾸지 않고 그대로 둔다.</summary>
internal sealed class CellStyles(XLWorkbook workbook)
{
    // 엑셀의 열 너비는 기본 글꼴의 숫자 수다. 숫자 하나가 7픽셀이고 좌우에 5픽셀이 더 붙는 것으로 본다.
    private const double DigitWidth = 7, CellPadding = 5, PixelsPerPoint = 96.0 / 72;

    // 같은 서식을 쓰는 칸이 많으므로 한 번 옮긴 것은 나눠 쓴다.
    private readonly Dictionary<IXLStyle, CellStyle> _known = [];
    private readonly string _font = workbook.Style.Font.FontName;
    private readonly double _size = workbook.Style.Font.FontSize;

    public CellStyle Read(IXLCell cell)
    {
        var style = cell.Style;
        if (_known.TryGetValue(style, out var known)) return known;
        var (font, fill, alignment, border) = (style.Font, style.Fill, style.Alignment, style.Border);
        var read = new CellStyle
        {
            Font = font.FontName == _font ? null : font.FontName,
            Size = font.FontSize == _size ? null : font.FontSize,
            Bold = font.Bold,
            Italic = font.Italic,
            Underline = font.Underline != XLFontUnderlineValues.None,
            Strike = font.Strikethrough,
            // 검은 글자는 엑셀의 기본이라, 어두운 테마에서도 읽히도록 자동으로 본다.
            Color = Hex(font.FontColor) is { } color && color != "#000000" ? color : null,
            Fill = fill.PatternType == XLFillPatternValues.None ? null : Hex(fill.BackgroundColor),
            Align = alignment.Horizontal switch
            {
                XLAlignmentHorizontalValues.Left => CellAlign.Left,
                XLAlignmentHorizontalValues.Center or XLAlignmentHorizontalValues.CenterContinuous => CellAlign.Center,
                XLAlignmentHorizontalValues.Right => CellAlign.Right,
                _ => CellAlign.General,
            },
            Vertical = alignment.Vertical switch
            {
                XLAlignmentVerticalValues.Top => CellVertical.Top,
                XLAlignmentVerticalValues.Center => CellVertical.Center,
                _ => CellVertical.Bottom,
            },
            Wrap = alignment.WrapText,
            NumberFormat = CellText.FormatOf(style.NumberFormat),
            Left = Edge(border.LeftBorder, border.LeftBorderColor),
            Top = Edge(border.TopBorder, border.TopBorderColor),
            Right = Edge(border.RightBorder, border.RightBorderColor),
            Bottom = Edge(border.BottomBorder, border.BottomBorderColor),
        };
        return _known[style] = read == CellStyle.Default ? CellStyle.Default : read;
    }

    public void Change(IXLRange range, CellStyleChange change)
    {
        if (change.Clear) range.Clear(XLClearOptions.NormalFormats);
        var style = range.Style;
        if (change.Font is { } font) style.Font.FontName = font.Length == 0 ? _font : font;
        if (change.Size is { } size) style.Font.FontSize = size > 0 ? size : _size;
        if (change.Bold is { } bold) style.Font.Bold = bold;
        if (change.Italic is { } italic) style.Font.Italic = italic;
        if (change.Underline is { } underline) style.Font.Underline = underline ? XLFontUnderlineValues.Single : XLFontUnderlineValues.None;
        if (change.Strike is { } strike) style.Font.Strikethrough = strike;
        if (change.Color is { } color) style.Font.FontColor = color.Length == 0 ? workbook.Style.Font.FontColor : XLColor.FromHtml(color);
        if (change.Fill is { } fill)
        {
            if (fill.Length == 0) style.Fill.PatternType = XLFillPatternValues.None;
            else style.Fill.BackgroundColor = XLColor.FromHtml(fill);
        }
        if (change.Align is { } align)
            style.Alignment.Horizontal = align switch
            {
                CellAlign.Left => XLAlignmentHorizontalValues.Left,
                CellAlign.Center => XLAlignmentHorizontalValues.Center,
                CellAlign.Right => XLAlignmentHorizontalValues.Right,
                _ => XLAlignmentHorizontalValues.General,
            };
        if (change.Vertical is { } vertical)
            style.Alignment.Vertical = vertical switch
            {
                CellVertical.Top => XLAlignmentVerticalValues.Top,
                CellVertical.Center => XLAlignmentVerticalValues.Center,
                _ => XLAlignmentVerticalValues.Bottom,
            };
        if (change.Wrap is { } wrap) style.Alignment.WrapText = wrap;
        if (change.NumberFormat is { } format)
        {
            if (format.Length == 0) style.NumberFormat.NumberFormatId = 0;
            else style.NumberFormat.Format = format;
        }
        var border = style.Border;
        if (change.Left is { } left) (border.LeftBorder, border.LeftBorderColor) = (Line(left.Line), ColorOf(left));
        if (change.Top is { } top) (border.TopBorder, border.TopBorderColor) = (Line(top.Line), ColorOf(top));
        if (change.Right is { } right) (border.RightBorder, border.RightBorderColor) = (Line(right.Line), ColorOf(right));
        if (change.Bottom is { } bottom) (border.BottomBorder, border.BottomBorderColor) = (Line(bottom.Line), ColorOf(bottom));
    }

    public static double? Width(IXLWorksheet sheet, int column) =>
        sheet.Column(column).Width is var width && Math.Abs(width - sheet.ColumnWidth) < 0.01 ? null : width * DigitWidth + CellPadding;

    public static void SetWidth(IXLWorksheet sheet, int column, double? pixels) =>
        sheet.Column(column).Width = pixels is { } width ? Math.Clamp((width - CellPadding) / DigitWidth, 0, 255) : sheet.ColumnWidth;

    public static double? Height(IXLWorksheet sheet, int row) =>
        sheet.Row(row).Height is var height && Math.Abs(height - sheet.RowHeight) < 0.01 ? null : height * PixelsPerPoint;

    private CellEdge Edge(XLBorderStyleValues line, XLColor color) => line switch
    {
        XLBorderStyleValues.None => default,
        XLBorderStyleValues.Thick => new(CellLine.Thick, Ink(color)),
        XLBorderStyleValues.Double => new(CellLine.Double, Ink(color)),
        XLBorderStyleValues.Medium or XLBorderStyleValues.MediumDashed or XLBorderStyleValues.MediumDashDot or XLBorderStyleValues.MediumDashDotDot
            => new(CellLine.Medium, Ink(color)),
        XLBorderStyleValues.Dashed or XLBorderStyleValues.Dotted or XLBorderStyleValues.DashDot or XLBorderStyleValues.DashDotDot
            or XLBorderStyleValues.SlantDashDot => new(CellLine.Dashed, Ink(color)),
        _ => new(CellLine.Thin, Ink(color)),
    };

    private string? Ink(XLColor color) => Hex(color) is { } hex && hex != "#000000" ? hex : null;

    private static XLColor ColorOf(CellEdge edge) => edge.Color is { } color ? XLColor.FromHtml(color) : XLColor.Black;

    private static XLBorderStyleValues Line(CellLine line) => line switch
    {
        CellLine.Thin => XLBorderStyleValues.Thin,
        CellLine.Medium => XLBorderStyleValues.Medium,
        CellLine.Thick => XLBorderStyleValues.Thick,
        CellLine.Dashed => XLBorderStyleValues.Dashed,
        CellLine.Double => XLBorderStyleValues.Double,
        _ => XLBorderStyleValues.None,
    };

    private string? Hex(XLColor color)
    {
        if (!color.HasValue) return null;
        var (found, tint) = (color, 0.0);
        if (color.ColorType == XLColorType.Theme) (found, tint) = (workbook.Theme.ResolveThemeColor(color.ThemeColor), color.ThemeTint);
        var rgb = found.Color;
        // 엑셀의 농담: 음수면 검정 쪽으로, 양수면 흰색 쪽으로 그만큼 옮긴다.
        int Tinted(int part) => (int)Math.Round(tint < 0 ? part * (1 + tint) : part + (255 - part) * tint);
        return $"#{Tinted(rgb.R):X2}{Tinted(rgb.G):X2}{Tinted(rgb.B):X2}";
    }
}
