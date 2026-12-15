using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace MediaPlayer.App;

/// <summary>표에서 칸을 고르고 고치는 일. 수식 입력줄, 찾기, 복사·붙여넣기·채우기, 행·열 넣고 빼기, 오른쪽 클릭 메뉴.</summary>
public partial class MainWindow
{
    // 고른 칸이 이보다 많으면 합계를 내지 않고 칸 수만 보여 준다.
    private const int SummaryLimit = 200_000;

    /// <summary>이 프로그램에서 복사해 둔 칸. 붙여 넣을 때까지 그대로면 글자가 아니라 칸을 복사해서 수식의 상대 참조가 옮겨진다.</summary>
    private sealed record CopiedCells(TableEditor Table, TableSheetEditor Sheet, int Top, int Left, List<List<string>> Input, string Text)
    {
        public int Rows => Input.Count;
        public int Columns => Input[0].Count;
    }

    private CopiedCells? _copied;
    // 수식 입력줄에서 고치고 있는 칸과 고치기 전 글자. 입력줄에 포커스가 들어올 때 정해 두어서, 다른 칸을 눌러 포커스가 나가도
    // 원래 칸에 넣고, 글자를 바꾸지 않았으면 넣지 않는다.
    private (TableSheetEditor Sheet, int Row, int Column, string Text)? _formulaTarget;
    private string? _selectionSummary;
    private bool _summaryQueued;

    private void OnTableCellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
    {
        if (_sheet is null || e.EditAction != DataGridEditAction.Commit || e.EditingElement is not TextBox box) return;
        var row = e.Row.GetIndex();
        var column = e.Column.DisplayIndex;
        // 이미 있는 칸이라 행·열이 늘지 않으므로 편집이 끝나는 자리에서 바로 넣어도 된다.
        _sheet.SetCell(row, column, box.Text);
    }

    private (int Row, int Column) CurrentPosition()
    {
        var cell = TableView.CurrentCell;
        var row = cell.Item is TableRow r ? r.Number - 1 : 0;
        var column = cell.Column?.DisplayIndex ?? 0;
        return (Math.Max(0, row), Math.Max(0, column));
    }

    private List<(int Row, int Column)> SelectedPositions()
    {
        if (_sheet is null) return [];
        var positions = TableView.SelectedCells
            .Where(c => c.Item is TableRow && c.Column is not null)
            .Select(c => (((TableRow)c.Item).Number - 1, c.Column.DisplayIndex))
            .ToList();
        return positions.Count > 0 ? positions : [CurrentPosition()];
    }

    /// <summary>고른 칸이 빈틈없는 네모 한 덩어리면 그 자리와 크기.</summary>
    private static (int Top, int Left, int Rows, int Columns)? BlockOf(List<(int Row, int Column)> cells)
    {
        var (top, left) = (cells.Min(p => p.Row), cells.Min(p => p.Column));
        var (rows, columns) = (cells.Max(p => p.Row) - top + 1, cells.Max(p => p.Column) - left + 1);
        return (long)rows * columns == cells.Count ? (top, left, rows, columns) : null;
    }

    private void OnTableCurrentCellChanged(object? sender, EventArgs e) => UpdateFormulaBar();

    private void OnTableSelectedCellsChanged(object sender, SelectedCellsChangedEventArgs e) => QueueSelectionSummary();

    // 끌어서 고르는 동안 칸마다 불리므로, 화면이 한가할 때 한 번만 계산한다.
    private void QueueSelectionSummary()
    {
        if (_summaryQueued) return;
        _summaryQueued = true;
        Dispatcher.BeginInvoke(() =>
        {
            _summaryQueued = false;
            var summary = SelectionSummary();
            if (summary == _selectionSummary) return;
            _selectionSummary = summary;
            UpdateTableUi();
        }, DispatcherPriority.Background);
    }

    /// <summary>엑셀 상태 표시줄처럼, 여러 칸을 골랐을 때 숫자의 합계·평균·개수.</summary>
    private string? SelectionSummary()
    {
        var count = TableView.SelectedCells.Count;
        if (_sheet is null || count < 2) return null;
        if (count > SummaryLimit) return $"{count:N0}칸";
        var numbers = new List<double>();
        foreach (var cell in TableView.SelectedCells)
        {
            if (cell.Item is not TableRow row || cell.Column is null) continue;
            var column = cell.Column.DisplayIndex;
            // 수식은 계산한 값을, 나머지는 표시 형식으로 반올림되기 전의 칸 글자를 읽는다.
            var input = row.Input[column];
            if (TableText.TryParseNumber(input.StartsWith('=') ? row[column] : input, out var number)) numbers.Add(number);
        }
        if (numbers.Count == 0) return $"{count:N0}칸";
        return $"합계 {numbers.Sum():#,##0.####} · 평균 {numbers.Average():#,##0.####} · 숫자 {numbers.Count:N0}개";
    }

    private void UpdateFormulaBar()
    {
        if (_sheet is not { } sheet) return;
        var (row, column) = CurrentPosition();
        CellNameText.Text = $"{TableEditor.ColumnName(column)}{row + 1}";
        if (!FormulaBox.IsKeyboardFocused) FormulaBox.Text = row < sheet.Rows.Count ? sheet.Rows[row].Input[column] : "";
    }

    private void OnFormulaBoxGotFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_sheet is not { } sheet) return;
        // 칸에서 고치던 글자가 있으면 먼저 넣고, 그 결과를 입력줄에서 이어 고친다.
        TableView.CommitEdit(DataGridEditingUnit.Row, true);
        var (row, column) = CurrentPosition();
        if (row >= sheet.Rows.Count || column >= sheet.ColumnCount) return;
        var text = sheet.Rows[row].Input[column];
        FormulaBox.Text = text;
        FormulaBox.CaretIndex = text.Length;
        _formulaTarget = (sheet, row, column, text);
    }

    private void OnFormulaBoxLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        CommitFormulaBox();
        UpdateFormulaBar();
    }

    private void CommitFormulaBox()
    {
        if (_formulaTarget is not var (sheet, row, column, text)) return;
        _formulaTarget = null;
        if (FormulaBox.Text != text && row < sheet.Rows.Count && column < sheet.ColumnCount) sheet.SetCell(row, column, FormulaBox.Text);
    }

    private void OnFormulaBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (_formulaTarget is not var (_, row, column, _)) return;
        switch (e.Key)
        {
            // 칸에서 고칠 때처럼 Enter는 넣고 아래 칸으로, Esc는 버리고 그 칸으로 간다.
            case Key.Enter:
                CommitFormulaBox();
                FocusCell(row + 1, column);
                e.Handled = true;
                break;
            case Key.Escape:
                _formulaTarget = null;
                FocusCell(row, column);
                e.Handled = true;
                break;
        }
    }

    private void FocusFindBox()
    {
        if (IsEditingCell) TableView.CommitEdit(DataGridEditingUnit.Row, true);
        FindBox.Focus();
        FindBox.SelectAll();
    }

    private void OnFindTextChanged(object sender, TextChangedEventArgs e) =>
        FindHint.Visibility = FindBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

    private void OnFindKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                FindInTable(forward: !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
                e.Handled = true;
                break;
            case Key.Escape:
                var (row, column) = CurrentPosition();
                FocusCell(row, column);
                e.Handled = true;
                break;
        }
    }

    /// <summary>지금 칸 다음(앞)부터 찾기 상자의 글자가 든 칸을 찾아 고른다. 끝까지 가면 처음으로 돌아와 이어 찾는다.</summary>
    private void FindInTable(bool forward)
    {
        if (_sheet is not { } sheet) return;
        var needle = FindBox.Text;
        if (needle.Length == 0)
        {
            FocusFindBox();
            return;
        }
        var (row, column) = CurrentPosition();
        var columns = sheet.ColumnCount;
        var total = (long)sheet.Rows.Count * columns;
        var start = (long)row * columns + column;
        for (long step = 1; step <= total; step++)
        {
            var at = ((start + (forward ? step : -step)) % total + total) % total;
            var (r, c) = ((int)(at / columns), (int)(at % columns));
            var line = sheet.Rows[r];
            // 화면에 보이는 값과 칸에 든 글자(수식) 어느 쪽에 있어도 찾는다.
            if (!line[c].Contains(needle, StringComparison.OrdinalIgnoreCase) &&
                !line.Input[c].Contains(needle, StringComparison.OrdinalIgnoreCase)) continue;
            SelectCell(r, c);
            return;
        }
        ShowStatus($"찾는 글자가 없어요: {needle}");
    }

    private void ClearSelectedCells()
    {
        if (_table is not { } table || _sheet is not { } sheet) return;
        table.Batch(() =>
        {
            foreach (var (row, column) in SelectedPositions()) sheet.SetCell(row, column, "");
        });
    }

    /// <summary>
    /// 고른 칸을 클립보드에 넣는다. 복사는 다른 프로그램에 붙여도 값이 보이도록 화면 글자를 넣고, 잘라내기는 옮겨 붙여도
    /// 수식이 그대로이도록 칸에 든 글자를 넣은 뒤 칸을 비운다. 고른 칸이 네모 한 덩어리가 아니면 하지 않고 false.
    /// </summary>
    private bool CopySelection(bool cut)
    {
        if (TakeSelection(remember: !cut, input: cut) is not { } text) return false;
        try
        {
            Clipboard.SetText(text);
        }
        catch (ExternalException)
        {
            // 다른 프로그램이 클립보드를 쥐고 있으면 실패한다.
            _copied = null;
            ShowStatus("지금은 클립보드를 쓸 수 없어요. 다시 해 주세요");
            return true;
        }
        if (cut) ClearSelectedCells();
        return true;
    }

    /// <summary>
    /// 고른 칸을 클립보드에 넣을 글로 만든다. input이면 칸에 든 글자, 아니면 화면 글자다. remember면 붙여 넣을 때 칸을 복사할 수 있게
    /// 기억해 둔다. 고른 칸이 네모 한 덩어리가 아니면 null.
    /// </summary>
    private string? TakeSelection(bool remember, bool input)
    {
        _copied = null;
        if (_table is not { } table || _sheet is not { } sheet) return null;
        if (BlockOf(SelectedPositions()) is not var (top, left, rows, columns)) return null;
        List<List<string>> Read(Func<TableRow, int, string> read) => Enumerable.Range(top, rows)
            .Select(r => Enumerable.Range(left, columns).Select(c => read(sheet.Rows[r], c)).ToList())
            .ToList();
        var inputs = Read((row, c) => row.Input[c]);
        var text = TableText.FormatClipboard(input ? inputs : Read((row, c) => row[c]));
        if (remember) _copied = new CopiedCells(table, sheet, top, left, inputs, text);
        return text;
    }

    /// <summary>복사해 둔 칸이 붙여 넣을 때까지 그대로인지. 클립보드가 바뀌었거나 그 칸을 고쳤으면 글자로 붙여야 한다.</summary>
    private CopiedCells? UnchangedCopy(string clipboard)
    {
        if (_copied is not { } copied || copied.Table != _table || copied.Text != clipboard) return null;
        if (copied.Top + copied.Rows > copied.Sheet.Rows.Count || copied.Left + copied.Columns > copied.Sheet.ColumnCount) return null;
        for (var r = 0; r < copied.Rows; r++)
            for (var c = 0; c < copied.Columns; c++)
                if (copied.Sheet.Rows[copied.Top + r].Input[copied.Left + c] != copied.Input[r][c]) return null;
        return copied;
    }

    /// <summary>
    /// 클립보드의 칸을 고른 자리부터 채운다. 모자라는 행·열은 늘린다. 이 프로그램에서 복사한 칸이면 엑셀처럼 수식의 상대 참조를
    /// 옮겨서 넣고, 엑셀·구글 시트 등에서 복사한 글이면 글자로 넣는다.
    /// </summary>
    private void PasteIntoTable()
    {
        if (_table is null) return;
        string text;
        try
        {
            if (!Clipboard.ContainsText()) return;
            text = Clipboard.GetText();
        }
        catch (ExternalException)
        {
            ShowStatus("지금은 클립보드를 읽을 수 없어요. 다시 해 주세요");
            return;
        }
        PasteText(text);
    }

    private void PasteText(string text)
    {
        if (_table is not { } table || _sheet is not { } sheet) return;
        var selected = SelectedPositions();
        var (startRow, startColumn) = (selected.Min(p => p.Row), selected.Min(p => p.Column));
        var block = BlockOf(selected);

        if (UnchangedCopy(text) is { } copied)
        {
            // 한 칸을 복사했으면 고른 칸 전부에, 여러 칸이면 고른 자리가 그 배수일 때 되풀이해서 넣는다.
            var (rows, columns) = block is var (_, _, r, c) && r % copied.Rows == 0 && c % copied.Columns == 0
                ? (r, c)
                : (copied.Rows, copied.Columns);
            var single = copied is { Rows: 1, Columns: 1 };
            var overlaps = !single && copied.Sheet == sheet &&
                           startRow < copied.Top + copied.Rows && copied.Top < startRow + rows &&
                           startColumn < copied.Left + copied.Columns && copied.Left < startColumn + columns;
            // 복사한 자리와 겹치게 붙이면 먼저 넣은 칸이 뒤에 복사할 칸을 덮어쓰므로 글자로 붙인다.
            if (!overlaps)
            {
                var targets = single
                    ? selected
                    : Enumerable.Range(0, rows).SelectMany(dr => Enumerable.Range(0, columns).Select(dc => (startRow + dr, startColumn + dc))).ToList();
                table.Batch(() =>
                {
                    foreach (var (row, column) in targets)
                        sheet.CopyCell(row, column, copied.Sheet,
                            copied.Top + (row - startRow) % copied.Rows, copied.Left + (column - startColumn) % copied.Columns);
                });
                ShowStatus($"{targets.Count:N0}칸을 붙여 넣었어요");
                return;
            }
        }

        var lines = TableText.ParseClipboard(text);
        if (lines.Count == 0) return;
        // 한 칸만 복사해 여러 칸을 골랐으면 고른 칸 전부에 넣는다.
        if (lines is [[var one]] && selected.Count > 1)
        {
            table.Batch(() =>
            {
                foreach (var (row, column) in selected) sheet.SetCell(row, column, one);
            });
            return;
        }
        table.Batch(() =>
        {
            for (var r = 0; r < lines.Count; r++)
                for (var c = 0; c < lines[r].Count; c++)
                    sheet.SetCell(startRow + r, startColumn + c, lines[r][c]);
        });
        ShowStatus($"{lines.Count:N0}행을 붙여 넣었어요");
    }

    /// <summary>
    /// 엑셀의 Ctrl+D·Ctrl+R. 고른 칸의 맨 위 행(맨 왼쪽 열)을 나머지 고른 칸에 복사한다.
    /// 한 줄만 골랐으면 바로 위(왼쪽) 칸을 가져온다.
    /// </summary>
    private void FillSelection(bool down)
    {
        if (_table is not { } table || _sheet is not { } sheet) return;
        var filled = 0;
        table.Batch(() =>
        {
            foreach (var group in SelectedPositions().GroupBy(p => down ? p.Column : p.Row))
            {
                var line = group.Select(p => down ? p.Row : p.Column).Order().ToList();
                var from = line.Count == 1 ? line[0] - 1 : line[0];
                if (from < 0) continue;
                foreach (var to in line.Count == 1 ? line : line.Skip(1))
                {
                    if (down) sheet.CopyCell(to, group.Key, sheet, from, group.Key);
                    else sheet.CopyCell(group.Key, to, sheet, group.Key, from);
                    filled++;
                }
            }
        });
        if (filled > 0) ShowStatus(down ? $"아래로 {filled:N0}칸을 채웠어요" : $"오른쪽으로 {filled:N0}칸을 채웠어요");
    }

    private void InsertRowsAtSelection(bool below)
    {
        if (_sheet is not { } sheet) return;
        var rows = SelectedPositions().Select(p => p.Row).Distinct().ToList();
        sheet.InsertRows(below ? rows.Max() + 1 : rows.Min(), rows.Count);
    }

    private void DeleteSelectedRows()
    {
        if (_sheet is not { } sheet) return;
        var rows = SelectedPositions().Select(p => p.Row).Distinct().ToList();
        sheet.DeleteRows(rows);
        ShowStatus($"{rows.Count:N0}행을 지웠어요");
    }

    private void InsertColumnsAtSelection(bool right)
    {
        if (_sheet is not { } sheet) return;
        var columns = SelectedPositions().Select(p => p.Column).Distinct().ToList();
        sheet.InsertColumns(right ? columns.Max() + 1 : columns.Min(), columns.Count);
    }

    private void DeleteSelectedColumns()
    {
        if (_sheet is not { } sheet) return;
        var columns = SelectedPositions().Select(p => p.Column).Distinct().ToList();
        sheet.DeleteColumns(columns);
        ShowStatus($"{columns.Count:N0}열을 지웠어요");
    }

    // 오른쪽 클릭한 칸이 고른 칸이 아니면 그 칸을 골라서, 메뉴가 누른 자리에 대해 동작하게 한다.
    private void OnTableRightClick(object sender, MouseButtonEventArgs e)
    {
        for (var element = e.OriginalSource as DependencyObject; element is not null; element = VisualTreeHelper.GetParent(element))
        {
            if (element is not DataGridCell cell) continue;
            if (!cell.IsSelected)
            {
                TableView.SelectedCells.Clear();
                cell.IsSelected = true;
            }
            TableView.CurrentCell = new DataGridCellInfo(cell);
            break;
        }
    }

    private void OnTableMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var menu = new ContextMenu();
        void Add(string header, string gesture, Action action, bool enabled = true)
        {
            var item = new MenuItem { Header = header, InputGestureText = gesture, IsEnabled = enabled };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        var block = BlockOf(SelectedPositions()) is not null;
        Add("잘라내기", "Ctrl+X", () => CopySelection(cut: true), block);
        Add("복사", "Ctrl+C", () => CopySelection(cut: false), block);
        Add("붙여넣기", "Ctrl+V", PasteIntoTable);
        Add("내용 지우기", "Delete", ClearSelectedCells);
        menu.Items.Add(new Separator());
        Add("아래로 채우기", "Ctrl+D", () => FillSelection(down: true));
        Add("오른쪽으로 채우기", "Ctrl+R", () => FillSelection(down: false));
        menu.Items.Add(new Separator());
        Add("위에 행 추가", "", () => InsertRowsAtSelection(below: false));
        Add("아래에 행 추가", "Ctrl++", () => InsertRowsAtSelection(below: true));
        Add("행 삭제", "Ctrl+-", DeleteSelectedRows);
        menu.Items.Add(new Separator());
        Add("왼쪽에 열 추가", "", () => InsertColumnsAtSelection(right: false));
        Add("오른쪽에 열 추가", "", () => InsertColumnsAtSelection(right: true));
        Add("열 삭제", "", DeleteSelectedColumns);
        menu.Items.Add(new Separator());
        Add("실행 취소", "Ctrl+Z", () => _table?.Undo(), _table?.CanUndo == true);
        Add("다시 실행", "Ctrl+Y", () => _table?.Redo(), _table?.CanRedo == true);
        TableView.ContextMenu = menu;
    }
}
