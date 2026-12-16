using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using RoboaEditor.Core;

namespace RoboaEditor.App;

/// <summary>
/// 표 열. 칸에는 화면 글자를 CellView로 그려 보여 주고, 고칠 때는 편집 상자에 칸에 든 그대로의 글자("Input[i]", 수식이면 "=…")를 넣는다.
/// 칸에 쓰는 것은 CellEditEnding에서 TableSheetEditor로 직접 해서 실행 취소 기록을 남긴다. 바인딩은 열이 편집 가능하도록
/// 양방향으로 두되, 인덱서 setter가 되돌려 쓰는 값을 무시한다.
/// </summary>
internal sealed class TableColumn : DataGridTextColumn
{
    public TableColumn(int index, TableSheetEditor sheet)
    {
        Index = index;
        Sheet = sheet;
        Binding = new Binding($"[{index}]") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.Explicit };
    }

    public int Index { get; }

    public TableSheetEditor Sheet { get; }

    protected override FrameworkElement GenerateElement(DataGridCell cell, object dataItem) => new CellView(this, cell);

    protected override FrameworkElement GenerateEditingElement(DataGridCell cell, object dataItem)
    {
        var box = (TextBox)base.GenerateEditingElement(cell, dataItem);
        BindingOperations.SetBinding(box, TextBox.TextProperty,
            new Binding($"Input[{Index}]") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.Explicit });
        return box;
    }

    public DataGrid Grid => DataGridOwner;

    public double WidthOf(int column) => DataGridOwner.Columns[column].ActualWidth;

    public double HeightOf(int row) =>
        (DataGridOwner.ItemContainerGenerator.ContainerFromIndex(row) as DataGridRow)?.ActualHeight is > 0 and var shown ? shown
        : Sheet.Rows[row].Height is var height && !double.IsNaN(height) ? Math.Max(height, DataGridOwner.MinRowHeight) : DataGridOwner.MinRowHeight;
}

/// <summary>
/// 칸 하나의 모습. 합친 칸과, 긴 글자가 옆 빈칸으로 넘쳐 나간 칸은 여러 칸이 한 그림을 나눠 그린다. 칸마다 전체 그림에서
/// 자기 자리만 그리므로, 스크롤해서 첫 칸이 화면 밖으로 나가도 나머지가 그대로 보인다.
/// </summary>
internal sealed class CellView : FrameworkElement
{
    private static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(CellView),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly DependencyProperty LookProperty = DependencyProperty.Register(nameof(Look), typeof(CellStyle), typeof(CellView),
        new FrameworkPropertyMetadata(CellStyle.Default, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
    // 값은 쓰지 않고, 바뀌면 다시 그리게만 한다: 행의 다른 칸이 바뀌었을 때와 테마를 바꿨을 때.
    private static readonly DependencyProperty RevisionProperty = DependencyProperty.Register("Revision", typeof(int), typeof(CellView),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly DependencyProperty ThemeProperty = DependencyProperty.Register("Theme", typeof(Brush), typeof(CellView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    // 격자선은 칸의 오른쪽과 아래쪽 바깥에 있다. 칸 안쪽에는 DataGridCell의 테두리가 1씩 있다.
    private const double Inset = 1, GridLine = 1;
    // 너비를 정하지 않은 열을 내용에 맞출 때, 긴 글자 하나가 열을 지나치게 넓히지 않게 하는 한도.
    private const double WidestFit = 320;

    private readonly TableColumn _column;
    private readonly DataGridCell _cell;

    public CellView(TableColumn column, DataGridCell cell)
    {
        (_column, _cell) = (column, cell);
        SetBinding(TextProperty, new Binding($"[{column.Index}]") { Mode = BindingMode.OneWay });
        SetBinding(LookProperty, new Binding($"Look[{column.Index}]") { Mode = BindingMode.OneWay });
        SetBinding(RevisionProperty, new Binding(nameof(TableRow.Revision)) { Mode = BindingMode.OneWay });
        SetResourceReference(ThemeProperty, "TableRowBrush");
        cell.Selected += (_, _) => InvalidateVisual();
        cell.Unselected += (_, _) => InvalidateVisual();
        cell.IsKeyboardFocusWithinChanged += (_, _) => InvalidateVisual();
    }

    private string Text => (string)GetValue(TextProperty) ?? "";
    private CellStyle Look => (CellStyle)GetValue(LookProperty);

    protected override Size MeasureOverride(Size available)
    {
        if (DataContext is not TableRow row) return default;
        // 합친 칸은 여러 열에 걸치므로 열 하나의 너비를 정하는 데 끼지 않는다.
        if (_column.Sheet.MergeAt(row.Number - 1, _column.Index) is not null) return new Size(0, 0);
        var natural = Math.Min(CellPainter.WidthOf(Text, Look), WidestFit);
        var width = double.IsInfinity(available.Width) ? natural : Math.Min(natural, available.Width);
        return new Size(width, CellPainter.HeightOf(Text, Look, double.IsInfinity(available.Width) ? natural : available.Width));
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (DataContext is not TableRow row || _column.Grid is null) return;
        var (sheet, r, c) = (_column.Sheet, row.Number - 1, _column.Index);
        var (width, height) = (RenderSize.Width, RenderSize.Height);
        // 이 칸이 맡는 자리. 격자선까지 덮는다.
        var slot = new Rect(-Inset, -Inset, width + 2 * Inset + GridLine, height + 2 * Inset + GridLine);
        var palette = CellPalette.Screen;
        var merge = sheet.MergeAt(r, c);
        var part = merge ?? Spill(row, c);
        var shared = part is { Rows: > 1 } or { Columns: > 1 };

        var (text, look, area) = (Text, Look, new Rect(0, 0, width, height));
        if (shared && part is { } whole)
        {
            (text, look) = (sheet.Rows[whole.Top][whole.Left], sheet.StyleAt(whole.Top, whole.Left));
            double x = 0, y = 0, w = 0, h = 0;
            for (var i = whole.Left; i <= whole.Right; i++)
            {
                if (i < c) x += _column.WidthOf(i);
                w += _column.WidthOf(i);
            }
            for (var i = whole.Top; i <= whole.Bottom; i++)
            {
                var tall = _column.HeightOf(i);
                if (i < r) y += tall;
                h += tall;
            }
            area = new Rect(-Inset - x, -Inset - y, w - GridLine, h - GridLine);
        }

        var fill = CellPainter.FillOf(merge is null ? Look : look)
            ?? (merge is not null ? palette.Paper : shared ? (Brush)FindResource(r % 2 == 0 ? "TableRowBrush" : "TableAltRowBrush") : null);
        if (fill is not null)
        {
            var ground = slot;
            // 넘친 글자의 마지막 칸은 격자선을 남기고, 가로 격자선은 줄마다 남긴다.
            if (merge is null && CellPainter.FillOf(Look) is null)
                ground = new Rect(slot.Left, slot.Top, slot.Width - (c == part!.Value.Right ? GridLine : 0), slot.Height - GridLine);
            dc.DrawRectangle(fill, null, ground);
            // 바탕을 칠하면 고른 칸의 색이 가려지므로 그 위에 다시 얹는다.
            if (_cell.IsSelected) dc.DrawRectangle((Brush)FindResource("SelectionBrush"), null, ground);
        }
        dc.PushClip(new RectangleGeometry(slot));
        CellPainter.DrawText(dc, area, text, look, palette);
        dc.Pop();

        var own = row.Look[c];
        double left = slot.Left - GridLine / 2, top = slot.Top - GridLine / 2, right = slot.Right - GridLine / 2, bottom = slot.Bottom - GridLine / 2;
        // 왼쪽과 위쪽 테두리는 앞 칸의 격자선 자리에 그려서, 앞 칸의 오른쪽·아래쪽 테두리와 한 줄로 겹친다.
        if (merge is null || c == merge.Value.Left) CellPainter.DrawEdge(dc, own.Left, new(left, slot.Top), new(left, bottom), palette);
        if (merge is null || r == merge.Value.Top) CellPainter.DrawEdge(dc, own.Top, new(slot.Left, top), new(right, top), palette);
        if (merge is null || c == merge.Value.Right) CellPainter.DrawEdge(dc, own.Right, new(right, slot.Top), new(right, bottom), palette);
        if (merge is null || r == merge.Value.Bottom) CellPainter.DrawEdge(dc, own.Bottom, new(slot.Left, bottom), new(right, bottom), palette);
        if (fill is not null && merge is null && _cell.IsKeyboardFocusWithin)
            dc.DrawRectangle(null, new Pen((Brush)FindResource("AccentBrush"), 1), new Rect(-Inset + 0.5, -Inset + 0.5, width + 2 * Inset - 1, height + 2 * Inset - 1));
    }

    /// <summary>이 칸에서 시작했거나 앞 칸에서 넘쳐 들어온 글자가 차지하는 칸들. 없으면 null.</summary>
    private CellRange? Spill(TableRow row, int column)
    {
        var sheet = _column.Sheet;
        var from = column;
        while (from > 0 && row[from].Length == 0) from--;
        if (row[from].Length == 0 || sheet.MergeAt(row.Number - 1, from) is not null) return null;
        var count = CellPainter.SpillOf(row[from], row.Look[from], from, sheet.ColumnCount, _column.WidthOf,
            c => row[c].Length == 0 && sheet.MergeAt(row.Number - 1, c) is null);
        return count > 1 && column < from + count ? new CellRange(row.Number - 1, from, 1, count) : null;
    }
}
