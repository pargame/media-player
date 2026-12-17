using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using RoboaEditor.Core;

namespace RoboaEditor.App;

// 고른 칸에 명령을 적용하는 법: 서식, 병합, 함수, 정렬, 열 너비. 합친 칸을 한 칸처럼 다루는 일도 여기서 한다.
public partial class ViewerPane
{
    private CellStyle CurrentStyle =>
        _sheet is { } sheet && CurrentPosition() is var (row, column) && row < sheet.Rows.Count ? sheet.StyleAt(row, column) : CellStyle.Default;

    private CellRange? CurrentMerge => _sheet is { } sheet && CurrentPosition() is var (row, column) ? sheet.MergeAt(row, column) : null;

    private void SetUpTableView()
    {
        TableView.PreviewKeyDown += OnTableNavigate;
        TableView.PreviewMouseLeftButtonUp += (_, _) => Dispatcher.BeginInvoke(PaintSelection);
        TableView.BeginningEdit += OnTableBeginningEdit;
        // 머리글 사이를 끌어 너비를 바꾸는 동안 합친 칸을 다시 그리고, 놓으면 파일에 저장할 너비로 기록한다.
        TableView.AddHandler(Thumb.DragDeltaEvent, new DragDeltaEventHandler((_, _) => RedrawMerges()), true);
        TableView.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) => KeepColumnWidths()), true);
    }

    // 합친 칸은 어디를 눌러도 왼쪽 위 칸을 고친다.
    private void OnTableBeginningEdit(object? sender, DataGridBeginningEditEventArgs e)
    {
        var (row, column) = (e.Row.GetIndex(), e.Column.DisplayIndex);
        if (_sheet?.MergeAt(row, column) is not { } merge || (row == merge.Top && column == merge.Left)) return;
        e.Cancel = true;
        Dispatcher.BeginInvoke(() =>
        {
            FocusCell(merge.Top, merge.Left);
            TableView.BeginEdit();
        });
    }

    // 합친 칸에서 화살표를 누르면 가려진 칸에 멈추지 않고 그 바깥으로 나간다.
    private void OnTableNavigate(object sender, KeyEventArgs e)
    {
        if (IsTypingInTable || KeyModifiers.Current != ModifierKeys.None || CurrentMerge is not { } merge || _sheet is not { } sheet) return;
        var (row, column) = CurrentPosition();
        (row, column) = e.Key switch
        {
            Key.Down or Key.Enter => (merge.Bottom + 1, column),
            Key.Up => (merge.Top - 1, column),
            Key.Right or Key.Tab => (row, merge.Right + 1),
            Key.Left => (row, merge.Left - 1),
            _ => (-1, -1),
        };
        if (row < 0 || column < 0 || row >= sheet.Rows.Count || column >= sheet.ColumnCount) return;
        e.Handled = true;
        FocusCell(row, column);
    }

    /// <summary>합친 칸 하나를 고르면 그 범위를 모두 고른 것으로 한다.</summary>
    private void SelectWholeMerge()
    {
        if (TableView.SelectedCells.Count != 1 || CurrentMerge is not { } merge || _sheet is not { } sheet) return;
        TableView.SelectedCells.Clear();
        foreach (var (row, column) in merge.Cells()) TableView.SelectedCells.Add(new DataGridCellInfo(sheet.Rows[row], TableView.Columns[column]));
        TableView.CurrentCell = new DataGridCellInfo(sheet.Rows[merge.Top], TableView.Columns[merge.Left]);
    }

    /// <summary>고른 칸을 네모 범위들로 나눈다. 한 덩어리면 하나다.</summary>
    private List<CellRange> SelectedRanges()
    {
        var cells = SelectedPositions();
        if (cells.Count == 0) return [];
        if (BlockOf(cells) is var (top, left, rows, columns)) return [new(top, left, rows, columns)];
        var ranges = new List<CellRange>();
        foreach (var line in cells.GroupBy(c => c.Row))
            foreach (var column in line.Select(c => c.Column).Order())
                if (ranges.Count > 0 && ranges[^1] is var last && last.Top == line.Key && last.Right + 1 == column) ranges[^1] = last with { Columns = last.Columns + 1 };
                else ranges.Add(new(line.Key, column, 1, 1));
        return ranges;
    }

    private void ForSelection(Action<TableSheetEditor, CellRange> run)
    {
        if (_sheet is not { } sheet) return;
        foreach (var range in SelectedRanges()) run(sheet, range);
    }

    private void ApplyStyle(CellStyleChange change) => ForSelection((sheet, range) => sheet.SetStyle(range, change));

    /// <summary>서식 복사를 눌러 두었으면, 방금 고른 칸에 그 서식을 그대로 입힌다.</summary>
    private void PaintSelection()
    {
        if (_painter is not { } style || _table is not { } table) return;
        _painter = null;
        table.Batch(() => ApplyStyle(CellStyleChange.Exactly(style)));
        _tableBar?.Refresh();
    }

    private void ToggleMerge()
    {
        if (_sheet is not { } sheet) return;
        if (CurrentMerge is { } merge)
        {
            sheet.Unmerge(merge);
            return;
        }
        foreach (var range in SelectedRanges().Where(r => r is not { Rows: 1, Columns: 1 }))
        {
            sheet.Merge(range);
            sheet.SetStyle(range, new() { Align = CellAlign.Center, Vertical = CellVertical.Center });
        }
    }

    /// <summary>표시 형식의 소수 자리를 하나 늘리거나 줄인다. 일반 형식이면 소수 한 자리부터 시작한다.</summary>
    internal static string ShiftDecimals(string format, int by)
    {
        if (format.Length == 0) return by > 0 ? "0.0" : "0";
        return string.Join(";", format.Split(';').Select(part =>
        {
            var dot = part.IndexOf("0.", StringComparison.Ordinal);
            if (dot >= 0)
            {
                var digits = part[(dot + 2)..].TakeWhile(c => c is '0' or '#').Count();
                var count = Math.Max(0, digits + by);
                return part[..(dot + 1)] + (count > 0 ? "." + new string('0', count) : "") + part[(dot + 2 + digits)..];
            }
            var last = part.LastIndexOf('0');
            return by > 0 && last >= 0 ? part[..(last + 1)] + ".0" + part[(last + 1)..] : part;
        }));
    }

    /// <summary>
    /// 여러 칸을 골랐으면 열마다 바로 아래 칸에(한 줄이면 오른쪽 칸에), 한 칸이면 그 위(없으면 왼쪽)로 이어진 숫자들을 계산하는 수식을 넣는다.
    /// </summary>
    private void InsertFunction(string function)
    {
        if (_sheet is not { } sheet) return;
        static string Name(int row, int column) => $"{TableEditor.ColumnName(column)}{row + 1}";
        if (CurrentMerge is null && SelectedRanges() is [var block] && block is not { Rows: 1, Columns: 1 })
        {
            if (block.Rows == 1) sheet.SetCell(block.Top, block.Right + 1, $"={function}({Name(block.Top, block.Left)}:{Name(block.Top, block.Right)})");
            else
                for (var c = block.Left; c <= block.Right; c++)
                    sheet.SetCell(block.Bottom + 1, c, $"={function}({Name(block.Top, c)}:{Name(block.Bottom, c)})");
            return;
        }
        var (row, column) = CurrentPosition();
        bool Number(int r, int c) => CellPainter.IsNumber(sheet.Rows[r][c]);
        var (top, left) = (row, column);
        while (top > 0 && Number(top - 1, column)) top--;
        while (left > 0 && Number(row, left - 1)) left--;
        var range = top < row ? $"{Name(top, column)}:{Name(row - 1, column)}" : left < column ? $"{Name(row, left)}:{Name(row, column - 1)}" : null;
        if (range is null) ShowStatus("계산할 숫자들을 고르거나, 숫자 바로 아래 칸에서 눌러 주세요");
        else sheet.SetCell(row, column, $"={function}({range})");
    }

    /// <summary>
    /// 지금 칸이 있는 열을 기준으로 정렬한다. 한 줄만 골랐으면 그 칸을 둘러싼 표 전체를 정렬하고, 첫 줄이 제목이면 그대로 둔다.
    /// </summary>
    private void SortSelection(bool descending)
    {
        if (_sheet is not { } sheet || SelectedRanges() is not [var range]) return;
        var (row, column) = CurrentPosition();
        if (range.Rows == 1) range = sheet.DataAround(row, column);
        column = Math.Clamp(column, range.Left, range.Right);
        ShowStatus(sheet.Sort(range, column, descending)
            ? $"{range.Rows:N0}행을 {TableEditor.ColumnName(column)}열로 정렬했어요"
            : "합친 칸이 있는 곳은 정렬할 수 없어요. 병합을 풀고 다시 해 주세요");
    }

    private void FitSelectedColumns()
    {
        if (_sheet is not { } sheet) return;
        foreach (var column in SelectedPositions().Select(p => p.Column).Distinct().ToList())
        {
            var widest = Enumerable.Range(0, sheet.Rows.Count).Where(r => sheet.MergeAt(r, column) is null)
                .Select(r => CellPainter.WidthOf(sheet.Rows[r][column], sheet.StyleAt(r, column))).DefaultIfEmpty(0).Max();
            sheet.SetColumnWidth(column, Math.Clamp(widest + 6, 40, 600));
        }
    }

    private void KeepColumnWidths()
    {
        if (_table is not { Formatted: true } table || _sheet is not { } sheet) return;
        var changed = TableView.Columns.OfType<TableColumn>().Where(c => c.Width.IsAbsolute && Math.Abs(c.ActualWidth - (sheet.WidthOf(c.Index) ?? 0)) >= 1)
            .Select(c => (c.Index, Width: c.ActualWidth)).ToList();
        if (changed.Count > 0) table.Batch(() => changed.ForEach(c => sheet.SetColumnWidth(c.Index, c.Width)));
    }

    private void RedrawMerges()
    {
        if (_sheet is not { Merges.Count: > 0 } sheet) return;
        foreach (var row in sheet.Merges.SelectMany(m => Enumerable.Range(m.Top, m.Rows)).Distinct())
            if (row < sheet.Rows.Count && TableView.ItemContainerGenerator.ContainerFromIndex(row) is not null) sheet.Rows[row].Redraw();
    }
}
