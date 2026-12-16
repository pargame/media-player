using System.Globalization;
using System.Windows;
using System.Windows.Media;
using RoboaEditor.Core;

namespace RoboaEditor.App;

/// <summary>칸을 그릴 바탕. Paper는 색을 칠하지 않은 칸의 바탕, Ink는 색을 정하지 않은 글자와 테두리의 색이다.</summary>
internal sealed record CellPalette(Brush Paper, Brush Ink)
{
    /// <summary>화면의 지금 테마.</summary>
    public static CellPalette Screen => new((Brush)Application.Current.FindResource("TableRowBrush"), (Brush)Application.Current.FindResource("TextPrimaryBrush"));

    /// <summary>종이.</summary>
    public static CellPalette Print { get; } = new(Brushes.White, Brushes.Black);
}

/// <summary>서식이 있는 칸 하나를 그리는 법. 화면(CellView)과 인쇄(TablePrint)가 같은 모양이 되도록 함께 쓴다.</summary>
internal static class CellPainter
{
    public const double PaddingX = 7, PaddingY = 3;
    // 통합 문서의 기본 글꼴 크기(11pt)를 앱의 표 글자 크기에 맞추고, 다른 크기도 같은 비율로 키운다.
    private const double BaseSize = 13, PixelsPerPoint = BaseSize / 11;
    // 이보다 낮은 줄에서는 세로 맞춤이 뜻이 없어서 가운데에 둔다.
    private const double PlainRowHeight = 32;
    // 바탕과 이만큼 차이 나지 않는 글자색은 읽기 어렵다.
    private const double MinContrast = 3;

    private static readonly Dictionary<(string?, bool, bool), Typeface> Faces = [];
    private static readonly Dictionary<(string, CellStyle), double> Widths = [];
    private static readonly Dictionary<(string?, string?, Color, Color), Brush> Inks = [];
    private static readonly Dictionary<string, Brush> Fills = [];

    private static Typeface FaceOf(CellStyle style)
    {
        var key = (style.Font, style.Bold, style.Italic);
        if (Faces.TryGetValue(key, out var face)) return face;
        var app = Application.Current?.TryFindResource("TextFont") as FontFamily ?? new FontFamily("Segoe UI, Malgun Gothic");
        var family = style.Font is { } name ? new FontFamily($"{name}, {app.Source}") : app;
        return Faces[key] = new Typeface(family, style.Italic ? FontStyles.Italic : FontStyles.Normal, style.Bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal);
    }

    private static FormattedText Layout(string text, CellStyle style, Brush ink)
    {
        // 줄 바꿈을 켜지 않은 칸은 엑셀처럼 한 줄로 보인다.
        var formatted = new FormattedText(style.Wrap ? text : text.ReplaceLineEndings(" "), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            FaceOf(style), style.Size is { } size ? size * PixelsPerPoint : BaseSize, ink, 1.0);
        if (style.Underline || style.Strike)
            formatted.SetTextDecorations(new TextDecorationCollection([.. style.Underline ? TextDecorations.Underline : [], .. style.Strike ? TextDecorations.Strikethrough : []]));
        return formatted;
    }

    public static bool IsNumber(string text) => TableText.TryParseNumber(text, out _);

    /// <summary>글자를 한 줄로 썼을 때 칸에 필요한 너비.</summary>
    public static double WidthOf(string text, CellStyle style)
    {
        if (text.Length == 0) return 0;
        var key = (text, style);
        if (Widths.TryGetValue(key, out var width)) return width;
        if (Widths.Count > 20_000) Widths.Clear();
        return Widths[key] = Layout(text, style, Brushes.Black).WidthIncludingTrailingWhitespace + 2 * PaddingX;
    }

    /// <summary>width 너비의 칸에 글자를 쓰는 데 필요한 높이.</summary>
    public static double HeightOf(string text, CellStyle style, double width)
    {
        var formatted = Layout(text.Length == 0 ? " " : text, style, Brushes.Black);
        if (style.Wrap && !double.IsInfinity(width)) formatted.MaxTextWidth = Math.Max(1, width - 2 * PaddingX);
        return formatted.Height + 2 * PaddingY;
    }

    /// <summary>칸보다 긴 글자가 엑셀처럼 오른쪽 빈칸으로 넘쳐 나가며 차지하는 칸 수. 넘치지 않으면 1이다.</summary>
    public static int SpillOf(string text, CellStyle style, int column, int columns, Func<int, double> widthOf, Func<int, bool> isFree)
    {
        if (text.Length == 0 || style.Wrap || style.Align is CellAlign.Right or CellAlign.Center || (style.Align == CellAlign.General && IsNumber(text))) return 1;
        var need = WidthOf(text, style) - widthOf(column);
        var count = 1;
        while (need > 0 && column + count < columns && isFree(column + count)) need -= widthOf(column + count++);
        return count;
    }

    public static void DrawText(DrawingContext dc, Rect area, string text, CellStyle style, CellPalette palette)
    {
        if (text.Length == 0 || area.Width <= 2 * PaddingX) return;
        var formatted = Layout(text, style, InkOf(style, palette));
        var inner = area.Width - 2 * PaddingX;
        if (style.Wrap) formatted.MaxTextWidth = inner;
        else if (formatted.Width > inner)
        {
            formatted.MaxTextWidth = inner;
            formatted.MaxLineCount = 1;
            formatted.Trimming = TextTrimming.CharacterEllipsis;
        }
        var align = style.Align == CellAlign.General ? IsNumber(text) ? CellAlign.Right : CellAlign.Left : style.Align;
        formatted.TextAlignment = align switch { CellAlign.Right => TextAlignment.Right, CellAlign.Center => TextAlignment.Center, _ => TextAlignment.Left };
        // MaxTextWidth가 없으면 맞춤의 기준이 글자를 놓는 자리가 된다.
        var x = formatted.MaxTextWidth > 0 || align == CellAlign.Left ? area.Left + PaddingX
            : align == CellAlign.Right ? area.Right - PaddingX : area.Left + area.Width / 2;
        var spare = area.Height - formatted.Height;
        var y = style.Vertical == CellVertical.Center || area.Height <= PlainRowHeight ? spare / 2 : style.Vertical == CellVertical.Top ? PaddingY : spare - PaddingY;
        dc.DrawText(formatted, new Point(x, area.Top + Math.Max(0, y)));
    }

    public static void DrawEdge(DrawingContext dc, CellEdge edge, Point from, Point to, CellPalette palette)
    {
        if (edge.Line == CellLine.None) return;
        var ink = edge.Color is { } color ? BrushOf(color) : palette.Ink;
        var pen = new Pen(ink, edge.Line switch { CellLine.Medium => 2, CellLine.Thick => 3, _ => 1 }) { StartLineCap = PenLineCap.Square, EndLineCap = PenLineCap.Square };
        if (edge.Line == CellLine.Dashed) (pen.DashStyle, pen.StartLineCap, pen.EndLineCap) = (new DashStyle([3, 2], 0), PenLineCap.Flat, PenLineCap.Flat);
        if (edge.Line != CellLine.Double)
        {
            dc.DrawLine(pen, from, to);
            return;
        }
        var shift = from.X == to.X ? new Vector(1, 0) : new Vector(0, 1);
        dc.DrawLine(pen, from - shift, to - shift);
        dc.DrawLine(pen, from + shift, to + shift);
    }

    public static Brush? FillOf(CellStyle style) => style.Fill is { } fill ? BrushOf(fill) : null;

    /// <summary>글자색. 자동이면 바탕에서 잘 보이는 색이고, 정한 색이 칠하지 않은 바탕에서 잘 안 보이면 보일 때까지 바탕과 멀어지게 옮긴다.</summary>
    private static Brush InkOf(CellStyle style, CellPalette palette)
    {
        var (paper, ink) = (((SolidColorBrush)palette.Paper).Color, ((SolidColorBrush)palette.Ink).Color);
        var key = (style.Color, style.Fill, paper, ink);
        if (Inks.TryGetValue(key, out var known)) return known;
        var ground = style.Fill is { } fill ? Parse(fill) : paper;
        Color chosen;
        if (style.Color is { } color)
        {
            chosen = Parse(color);
            if (style.Fill is null)
            {
                var goal = Light(ground) > 0.4 ? Colors.Black : Colors.White;
                for (var i = 0; i < 8 && Contrast(chosen, ground) < MinContrast; i++) chosen = Mix(chosen, goal, 0.2);
            }
        }
        else chosen = style.Fill is null || Contrast(ink, ground) >= 4.5 ? ink : Light(ground) > 0.4 ? Colors.Black : Colors.White;
        return Inks[key] = Frozen(chosen);
    }

    private static Brush BrushOf(string hex) => Fills.TryGetValue(hex, out var brush) ? brush : Fills[hex] = Frozen(Parse(hex));

    private static Color Parse(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Color Mix(Color a, Color b, double part) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * part), (byte)(a.G + (b.G - a.G) * part), (byte)(a.B + (b.B - a.B) * part));

    // WCAG의 상대 휘도와 명암비.
    private static double Light(Color c)
    {
        static double Part(byte value) => value / 255.0 is var v && v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        return 0.2126 * Part(c.R) + 0.7152 * Part(c.G) + 0.0722 * Part(c.B);
    }

    private static double Contrast(Color a, Color b)
    {
        var (x, y) = (Light(a), Light(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }
}
