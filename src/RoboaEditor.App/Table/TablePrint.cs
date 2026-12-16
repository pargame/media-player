using System.Globalization;
using System.Windows;
using System.Windows.Media;
using RoboaEditor.Core;

namespace RoboaEditor.App;

/// <summary>인쇄할 시트의 내용을 떠 둔 것. 그 뒤에 화면에서 고쳐도 인쇄 결과는 바뀌지 않는다. Widths와 Heights는 정해 둔 것만 있고 나머지는 null이다.</summary>
internal sealed record TableContent(
    IReadOnlyList<IReadOnlyList<string>> Rows, IReadOnlyList<IReadOnlyList<CellStyle>>? Styles = null, IReadOnlyList<CellRange>? Merges = null,
    IReadOnlyList<double?>? Widths = null, IReadOnlyList<double>? Heights = null)
{
    public static TableContent Of(TableSheetEditor sheet) => new(
        sheet.Rows.Select(r => (IReadOnlyList<string>)Enumerable.Range(0, sheet.ColumnCount).Select(c => r[c]).ToList()).ToList(),
        sheet.Rows.Select(r => (IReadOnlyList<CellStyle>)r.Styles.ToList()).ToList(), sheet.Merges.ToList(),
        Enumerable.Range(0, sheet.ColumnCount).Select(sheet.WidthOf).ToList(), sheet.Rows.Select(r => r.Height).ToList());
}

/// <summary>
/// 표 한 장(시트)을 여러 쪽으로 나눈 인쇄 배치. 열 너비는 파일이 정한 것을 쓰고 없으면 내용에 맞추며, 종이 너비를 조금 넘으면 줄여서 한 쪽에 넣고,
/// 그래도 넘으면 열을 묶음으로 나눠 왼쪽 묶음부터 차례로 찍는다. 칸은 화면과 같은 CellPainter로, 테마와 상관없이 흰 바탕에 그린다.
/// </summary>
internal sealed class TablePrint
{
    private const double RowHeight = 20;
    private const double MinColumnWidth = 36;
    private const double MaxColumnWidth = 260;
    private const double HeaderHeight = 22;
    private const double FooterHeight = 20;
    // 이보다 더 줄여야 하면 글자가 너무 작아지므로 열을 나눠 찍는다.
    private const double MinScale = 0.6;

    private static readonly Typeface Font = new("Malgun Gothic");
    private static readonly Brush Faint = Frozen(new SolidColorBrush(Color.FromRgb(0x70, 0x70, 0x70)));
    private static readonly Pen Grid = FrozenPen(new SolidColorBrush(Color.FromRgb(0xC8, 0xC8, 0xC8)), 0.6);

    private readonly TableContent _table;
    private readonly string _title;
    private readonly PrintPaper _paper;
    // 행마다 그 행에 걸친 병합. 칸마다 병합 전부를 훑으면 큰 표에서 너무 오래 걸린다.
    private readonly Dictionary<int, List<CellRange>> _merges = [];
    private readonly double[] _widths;
    private readonly double[] _heights;
    private readonly double _scale;
    private readonly List<(int First, int Count)> _strips = [];
    private readonly List<(int First, int Count)> _blocks = [];

    public TablePrint(TableContent table, string title, PrintPaper paper)
    {
        (_table, _title, _paper) = (table, title, paper);
        var (rows, columns) = Used(table);
        foreach (var merge in table.Merges ?? [])
            for (var r = merge.Top; r <= Math.Min(merge.Bottom, rows - 1); r++)
            {
                if (!_merges.TryGetValue(r, out var here)) _merges[r] = here = [];
                here.Add(merge);
            }
        _widths = Enumerable.Range(0, columns).Select(c => ColumnWidth(c, rows)).ToArray();
        _heights = Enumerable.Range(0, rows).Select(RowHeightOf).ToArray();

        var content = paper.Content;
        var total = _widths.Sum();
        _scale = total <= content.Width ? 1 : Math.Max(MinScale, content.Width / total);
        var across = content.Width / _scale;
        for (var c = 0; c < columns; c++) _widths[c] = Math.Min(_widths[c], across);
        Split(_widths, across, _strips);
        Split(_heights, (content.Height - HeaderHeight - FooterHeight) / _scale, _blocks);
    }

    public int PageCount => _blocks.Count * _strips.Count;

    public Visual Page(int index)
    {
        var (left, across) = _strips[index % _strips.Count];
        var (top, down) = _blocks[index / _strips.Count];
        var content = _paper.Content;

        var visual = new DrawingVisual();
        using var dc = visual.RenderOpen();
        dc.DrawText(Note(_title, content.Width), new Point(content.Left, content.Top));
        var footer = Note($"{index + 1} / {PageCount}", content.Width);
        dc.DrawText(footer, new Point(content.Left + (content.Width - footer.Width) / 2, content.Bottom - footer.Height));

        dc.PushTransform(new TranslateTransform(content.Left, content.Top + HeaderHeight));
        dc.PushTransform(new ScaleTransform(_scale, _scale));
        // 쪽에 걸친 칸은 자기 쪽에 든 만큼만 보인다.
        dc.PushClip(new RectangleGeometry(new Rect(-1.5, -1.5, Sum(_widths, left, across) + 3, Sum(_heights, top, down) + 3)));
        Rect Place(CellRange area) => new(Sum(_widths, left, area.Left - left), Sum(_heights, top, area.Top - top), Sum(_widths, area.Left, area.Columns), Sum(_heights, area.Top, area.Rows));
        for (var r = top; r < top + down; r++)
            for (var c = left; c < left + across; c++)
            {
                // 합친 칸은 이 쪽에서 처음 만난 자리에서 한 번만 그린다.
                var area = MergeAt(r, c) ?? new CellRange(r, c, 1, 1);
                if (r != Math.Max(area.Top, top) || c != Math.Max(area.Left, left)) continue;
                DrawCell(dc, area, Place(area));
            }
        // 긴 글자는 옆 빈칸의 격자선 위로 넘쳐 나가므로 나중에 쓴다.
        for (var r = top; r < top + down; r++)
            for (var c = left; c < left + across; c++)
            {
                if (MergeAt(r, c) is not null || Text(r, c).Length == 0) continue;
                var row = r;
                var span = CellPainter.SpillOf(Text(r, c), Style(r, c), c, _widths.Length, i => _widths[i], i => Text(row, i).Length == 0 && MergeAt(row, i) is null);
                CellPainter.DrawText(dc, Place(new(r, c, 1, span)), Text(r, c), Style(r, c), CellPalette.Print);
            }
        return visual;
    }

    private void DrawCell(DrawingContext dc, CellRange area, Rect place)
    {
        var style = Style(area.Top, area.Left);
        dc.DrawRectangle(CellPainter.FillOf(style), Grid, place);
        if (area is not { Rows: 1, Columns: 1 }) CellPainter.DrawText(dc, place, Text(area.Top, area.Left), style, CellPalette.Print);
        // 합친 칸의 테두리는 가장자리에 있는 칸들이 저마다 갖고 있다.
        CellPainter.DrawEdge(dc, style.Left, place.TopLeft, place.BottomLeft, CellPalette.Print);
        CellPainter.DrawEdge(dc, style.Top, place.TopLeft, place.TopRight, CellPalette.Print);
        CellPainter.DrawEdge(dc, Style(area.Top, area.Right).Right, place.TopRight, place.BottomRight, CellPalette.Print);
        CellPainter.DrawEdge(dc, Style(area.Bottom, area.Left).Bottom, place.BottomLeft, place.BottomRight, CellPalette.Print);
    }

    /// <summary>뒤쪽의 빈 행과 빈 열을 뺀 크기. 테두리나 색이 있는 칸과 합친 칸은 비어 있어도 찍는다.</summary>
    private static (int Rows, int Columns) Used(TableContent table)
    {
        int rows = 0, columns = 0;
        for (var r = 0; r < table.Rows.Count; r++)
            for (var c = 0; c < table.Rows[r].Count; c++)
            {
                var plain = table.Styles?[r][c] is null or { Fill: null, Left.Line: CellLine.None, Top.Line: CellLine.None, Right.Line: CellLine.None, Bottom.Line: CellLine.None };
                if (plain && table.Rows[r][c].Length == 0) continue;
                (rows, columns) = (r + 1, Math.Max(columns, c + 1));
            }
        foreach (var merge in table.Merges ?? [])
            if (merge.Top < rows) (rows, columns) = (Math.Max(rows, Math.Min(merge.Bottom + 1, table.Rows.Count)), Math.Max(columns, merge.Right + 1));
        return (rows, columns);
    }

    private double ColumnWidth(int column, int rows)
    {
        if (_table.Widths?[column] is { } width) return width;
        // 칸마다 재면 행이 많은 표에서 너무 오래 걸리므로, 열에서 가장 길어 보이는 글자 하나만 잰다.
        var (longest, weight) = (-1, 0);
        for (var r = 0; r < rows; r++)
            if (MergeAt(r, column) is null && Weight(Text(r, column)) is var w && w > weight) (longest, weight) = (r, w);
        return Math.Clamp(longest < 0 ? 0 : CellPainter.WidthOf(Text(longest, column), Style(longest, column)), MinColumnWidth, MaxColumnWidth);
    }

    private double RowHeightOf(int row)
    {
        if (_table.Heights?[row] is { } height && !double.IsNaN(height)) return height;
        var tallest = RowHeight;
        for (var c = 0; c < _widths.Length; c++)
            if (Style(row, c) is { Wrap: true } or { Size: not null } && MergeAt(row, c) is null)
                tallest = Math.Max(tallest, CellPainter.HeightOf(Text(row, c), Style(row, c), _widths[c]));
        return tallest;
    }

    private string Text(int row, int column) => column < _table.Rows[row].Count ? _table.Rows[row][column] : "";

    private CellStyle Style(int row, int column) => _table.Styles is { } styles && row < styles.Count && column < styles[row].Count ? styles[row][column] : CellStyle.Default;

    private CellRange? MergeAt(int row, int column)
    {
        if (_merges.TryGetValue(row, out var here))
            foreach (var merge in here)
                if (merge.Left <= column && column <= merge.Right) return merge;
        return null;
    }

    /// <summary>차례로 room에 들어가는 만큼씩 묶는다. 혼자서도 넘치는 것은 혼자 한 묶음이 된다.</summary>
    private static void Split(double[] sizes, double room, List<(int First, int Count)> into)
    {
        for (var i = 0; i < sizes.Length;)
        {
            var first = i;
            double used = 0;
            while (i < sizes.Length && (i == first || used + sizes[i] <= room + 0.5)) used += sizes[i++];
            into.Add((first, i - first));
        }
    }

    // count가 음수면 그만큼 앞쪽에 있다는 뜻이라 음수 길이를 돌려준다.
    private static double Sum(double[] sizes, int first, int count)
    {
        double sum = 0;
        for (var i = 0; i < count; i++) sum += first + i < sizes.Length ? sizes[first + i] : 0;
        for (var i = count; i < 0; i++) sum -= sizes[first + i];
        return sum;
    }

    // 한글처럼 폭이 넓은 글자는 둘로 쳐서, 재지 않고도 가장 길어 보이는 글자를 고른다.
    private static int Weight(string text)
    {
        var weight = 0;
        foreach (var ch in text) weight += ch > 0x2E7F ? 2 : 1;
        return weight;
    }

    private static FormattedText Note(string text, double width) =>
        new(text.ReplaceLineEndings(" "), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Font, 11, Faint, 1.0)
        {
            MaxTextWidth = Math.Max(1, width),
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis,
        };

    private static Brush Frozen(Brush brush)
    {
        brush.Freeze();
        return brush;
    }

    private static Pen FrozenPen(Brush brush, double thickness)
    {
        var pen = new Pen(Frozen(brush), thickness);
        pen.Freeze();
        return pen;
    }
}
