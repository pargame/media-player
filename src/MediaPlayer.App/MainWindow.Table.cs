using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MediaPlayer.Core;

namespace MediaPlayer.App;

/// <summary>CSV·엑셀 표 파일을 엑셀처럼 고치는 화면.</summary>
public partial class MainWindow
{
    // 칸을 고친 뒤 이만큼 더 고치지 않으면 수식을 다시 계산한다.
    private static readonly TimeSpan RecalculateDelay = TimeSpan.FromMilliseconds(300);

    private TableEditor? _table;
    private TableSheetEditor? _sheet;
    private ITableFormat? _tableFormat;
    private bool _savingTable;
    // 원본에 저장하면 빠지는 것이 있다는 알림에 사용자가 그래도 저장하겠다고 답한 경로.
    private string? _acceptedSaveWarning;
    private DispatcherTimer? _recalculateTimer;
    private int _recalculateVersion;

    private async Task OpenTableAsync(ITableFormat format, string path)
    {
        var version = ++_openVersion;
        _currentPath = path;
        try
        {
            var file = await Task.Run(() => format.Read(path));
            if (version != _openVersion) return;

            _video?.Stop();
            ClearImageContent();
            var editor = new TableEditor(file);
            _table = editor;
            _tableFormat = format;
            _acceptedSaveWarning = null;
            foreach (var sheet in editor.Sheets) sheet.ColumnsChanged += (s, _) => { if (s == _sheet) BuildTableColumns(); };
            editor.StateChanged += (_, _) =>
            {
                UpdateTableUi();
                ScheduleRecalculate();
            };
            editor.Reverted += (_, sheet) => ShowSheet(sheet);
            SheetTabs.DisplayMemberPath = nameof(TableSheetEditor.Name);
            SheetTabs.ItemsSource = editor.Sheets;
            SheetTabs.Visibility = editor.Sheets.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            SetKind(MediaKind.Table);
            ShowSheet(editor.Sheets[0]);
        }
        catch (Exception ex)
        {
            if (version == _openVersion) ShowStatus($"표를 열지 못했어요: {ex.Message}");
        }
    }

    private void ShowSheet(TableSheetEditor sheet)
    {
        if (_sheet == sheet) return;
        if (IsEditingCell) TableView.CommitEdit(DataGridEditingUnit.Row, true);
        _sheet = sheet;
        if (SheetTabs.SelectedItem != sheet) SheetTabs.SelectedItem = sheet;
        BuildTableColumns();
        TableView.ItemsSource = sheet.Rows;
        UpdateTableUi();
        _ = Dispatcher.BeginInvoke(FocusFirstCell, DispatcherPriority.Loaded);
    }

    private void OnSheetTabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SheetTabs.SelectedItem is TableSheetEditor sheet) ShowSheet(sheet);
    }

    // 칸을 고칠 때마다 형식에 지금 표를 넘겨 수식 결과와 표시 형식을 다시 받아 온다. 계산하는 동안 또 고치면 앞 결과는 버린다.
    private void ScheduleRecalculate()
    {
        _recalculateVersion++;
        if (_tableFormat is not ITableCalculator) return;
        if (_recalculateTimer is null)
        {
            _recalculateTimer = new DispatcherTimer { Interval = RecalculateDelay };
            _recalculateTimer.Tick += async (_, _) =>
            {
                _recalculateTimer.Stop();
                await RecalculateAsync();
            };
        }
        _recalculateTimer.Stop();
        _recalculateTimer.Start();
    }

    private async Task RecalculateAsync()
    {
        if (_table is not { } table || _tableFormat is not ITableCalculator calculator) return;
        var version = _recalculateVersion;
        var snapshot = table.Snapshot();
        try
        {
            var result = await Task.Run(() => calculator.Calculate(snapshot));
            if (_table == table && version == _recalculateVersion) table.ApplyCalculated(result);
        }
        catch (Exception ex)
        {
            if (_table == table) ShowStatus($"수식을 계산하지 못했어요: {ex.Message}");
        }
    }

    // 칸에 키보드 포커스가 있어야 바로 글자를 쳐서 고치고 방향키로 옮겨 다닐 수 있다.
    private void FocusFirstCell()
    {
        if (_sheet is not { Rows.Count: > 0 } sheet || TableView.Columns.Count == 0) return;
        var info = new DataGridCellInfo(sheet.Rows[0], TableView.Columns[0]);
        TableView.CurrentCell = info;
        TableView.SelectedCells.Clear();
        TableView.SelectedCells.Add(info);
        TableView.UpdateLayout();
        if (TableView.ItemContainerGenerator.ContainerFromIndex(0) is DataGridRow row &&
            TableView.Columns[0].GetCellContent(row)?.Parent is DataGridCell cell)
            cell.Focus();
        else
            TableView.Focus();
    }

    private void ClearTable()
    {
        _recalculateTimer?.Stop();
        _recalculateVersion++;
        _table = null;
        _sheet = null;
        _tableFormat = null;
        TableView.ItemsSource = null;
        TableView.Columns.Clear();
        SheetTabs.ItemsSource = null;
        SheetTabs.Visibility = Visibility.Collapsed;
    }

    private void BuildTableColumns()
    {
        if (_sheet is not { } sheet) return;
        TableView.Columns.Clear();
        for (var i = 0; i < sheet.ColumnCount; i++)
        {
            TableView.Columns.Add(new TableColumn(i)
            {
                Header = TableEditor.ColumnName(i),
                ElementStyle = (Style)FindResource("TableCellText"),
                EditingElementStyle = (Style)FindResource("TableCellEditor"),
                MinWidth = 64,
                MaxWidth = 480,
                Width = DataGridLength.SizeToCells,
            });
        }
        UpdateTableUi();
    }

    private void UpdateTableUi()
    {
        if (_table is not { } table || _sheet is not { } sheet || _currentPath is null) return;
        UndoButton.IsEnabled = table.CanUndo;
        RedoButton.IsEnabled = table.CanRedo;
        var name = Path.GetFileName(_currentPath);
        var marked = table.IsDirty ? $"{name} *" : name;
        TitleText.Text = marked;
        Title = $"{marked} - {AppTitle}";
        SetDefaultStatus(DescribeFile(_currentPath, table.Description, table.Sheets.Count > 1 ? sheet.Name : null,
            $"{sheet.Rows.Count}행 × {sheet.ColumnCount}열", table.IsDirty ? "저장 안 함" : null));
    }

    private void OnTableCellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
    {
        if (_sheet is null || e.EditAction != DataGridEditAction.Commit || e.EditingElement is not TextBox box) return;
        var row = e.Row.GetIndex();
        var column = e.Column.DisplayIndex;
        // 이미 있는 칸이라 행·열이 늘지 않으므로 편집이 끝나는 자리에서 바로 넣어도 된다.
        _sheet.SetCell(row, column, box.Text);
    }

    private bool IsEditingCell => Keyboard.FocusedElement is TextBox box && IsInside(box, TableView);

    private static bool IsInside(DependencyObject element, DependencyObject container)
    {
        for (var current = element; current is not null; current = VisualTreeHelper.GetParent(current))
            if (current == container) return true;
        return false;
    }

    /// <summary>표를 보고 있을 때의 키. 처리했으면 true. 편집 중인 칸의 글자 입력은 건드리지 않는다.</summary>
    private bool HandleTableKey(KeyEventArgs e)
    {
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        var editing = IsEditingCell;
        switch (e.Key)
        {
            case Key.O when ctrl: ShowOpenDialog(); return true;
            case Key.S when ctrl && shift: SaveTableAs(); return true;
            case Key.S when ctrl:
                if (editing) TableView.CommitEdit(DataGridEditingUnit.Row, true);
                Dispatcher.BeginInvoke(() => _ = SaveTableAsync());
                return true;
            case Key.Z when ctrl && !editing: _table?.Undo(); return true;
            case Key.Y when ctrl && !editing: _table?.Redo(); return true;
            case Key.V when ctrl && !editing: PasteIntoTable(); return true;
            case Key.Delete when !editing: ClearSelectedCells(); return true;
            case Key.OemPlus or Key.Add when ctrl && !editing: InsertRowsAtSelection(below: true); return true;
            case Key.OemMinus or Key.Subtract when ctrl && !editing: DeleteSelectedRows(); return true;
            case Key.F11: ToggleFullscreen(); return true;
            case Key.Escape when _fullscreen && !editing: ToggleFullscreen(); return true;
            case Key.PageUp when ctrl && shift: Navigate(-1); return true;
            case Key.PageDown when ctrl && shift: Navigate(1); return true;
            case Key.PageUp when ctrl: ShowSheetBy(-1); return true;
            case Key.PageDown when ctrl: ShowSheetBy(1); return true;
            default: return false;
        }
    }

    /// <summary>엑셀처럼 Ctrl+PageUp/PageDown으로 이전·다음 시트로 간다. 시트가 하나면 같은 폴더의 이전·다음 표로 넘어간다.</summary>
    private void ShowSheetBy(int direction)
    {
        if (_table is not { } table || _sheet is not { } sheet) return;
        if (table.Sheets.Count <= 1)
        {
            Navigate(direction);
            return;
        }
        var index = Math.Clamp(sheet.Index + direction, 0, table.Sheets.Count - 1);
        ShowSheet(table.Sheets[index]);
    }

    private (int Row, int Column) CurrentPosition()
    {
        var cell = TableView.CurrentCell;
        var row = cell.Item is TableRow r && _sheet is not null ? _sheet.Rows.IndexOf(r) : 0;
        var column = cell.Column?.DisplayIndex ?? 0;
        return (Math.Max(0, row), Math.Max(0, column));
    }

    private List<(int Row, int Column)> SelectedPositions()
    {
        if (_sheet is not { } sheet) return [];
        var positions = TableView.SelectedCells
            .Where(c => c.Item is TableRow && c.Column is not null)
            .Select(c => (sheet.Rows.IndexOf((TableRow)c.Item), c.Column.DisplayIndex))
            .Where(p => p.Item1 >= 0)
            .ToList();
        return positions.Count > 0 ? positions : [CurrentPosition()];
    }

    private void ClearSelectedCells()
    {
        if (_table is not { } table || _sheet is not { } sheet) return;
        table.Batch(() =>
        {
            foreach (var (row, column) in SelectedPositions()) sheet.SetCell(row, column, "");
        });
    }

    /// <summary>엑셀·구글 시트에서 복사한 글(탭으로 칸, 줄바꿈으로 행을 나눔)을 지금 칸부터 채운다. 모자라는 행·열은 늘린다.</summary>
    private void PasteIntoTable()
    {
        if (_table is not { } table || _sheet is not { } sheet || !Clipboard.ContainsText()) return;
        var text = Clipboard.GetText().Replace("\r\n", "\n").TrimEnd('\n');
        var lines = text.Split('\n').Select(l => l.Split('\t')).ToList();
        var (startRow, startColumn) = CurrentPosition();
        // 한 칸만 복사해 여러 칸을 골랐으면 고른 칸 전부에 넣는다.
        if (lines is [[var single]] && TableView.SelectedCells.Count > 1)
        {
            table.Batch(() =>
            {
                foreach (var (row, column) in SelectedPositions()) sheet.SetCell(row, column, single);
            });
            return;
        }
        table.Batch(() =>
        {
            for (var r = 0; r < lines.Count; r++)
                for (var c = 0; c < lines[r].Length; c++)
                    sheet.SetCell(startRow + r, startColumn + c, lines[r][c]);
        });
        ShowStatus($"{lines.Count}행을 붙여 넣었어요");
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
        ShowStatus($"{rows.Count}행을 지웠어요");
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
        ShowStatus($"{columns.Count}열을 지웠어요");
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
        Add("위에 행 추가", "", () => InsertRowsAtSelection(below: false));
        Add("아래에 행 추가", "Ctrl++", () => InsertRowsAtSelection(below: true));
        Add("행 삭제", "Ctrl+-", DeleteSelectedRows);
        menu.Items.Add(new Separator());
        Add("왼쪽에 열 추가", "", () => InsertColumnsAtSelection(right: false));
        Add("오른쪽에 열 추가", "", () => InsertColumnsAtSelection(right: true));
        Add("열 삭제", "", DeleteSelectedColumns);
        menu.Items.Add(new Separator());
        Add("붙여넣기", "Ctrl+V", PasteIntoTable, Clipboard.ContainsText());
        Add("내용 지우기", "Delete", ClearSelectedCells);
        menu.Items.Add(new Separator());
        Add("실행 취소", "Ctrl+Z", () => _table?.Undo(), _table?.CanUndo == true);
        Add("다시 실행", "Ctrl+Y", () => _table?.Redo(), _table?.CanRedo == true);
        TableView.ContextMenu = menu;
    }

    /// <summary>표를 저장한다. target을 주지 않으면 원본에 저장하되, 원본 형식으로 쓸 수 없거나 빠지는 것이 있으면 먼저 묻는다.</summary>
    private async Task<bool> SaveTableAsync(string? target = null)
    {
        if (_table is not { } table || _tableFormat is not { } format || _currentPath is null || _savingTable) return false;
        if ((target ?? ResolveTableSavePath()) is not { } path) return false;
        var snapshot = table.Snapshot();
        _savingTable = true;
        try
        {
            await Task.Run(() => format.Write(snapshot, path));
            if (_table != table) return true;
            _currentPath = path;
            table.MarkSaved();
            ShowStatus($"저장했어요: {Path.GetFileName(path)}");
            UpdateNavigationButtons();
            return true;
        }
        catch (Exception ex)
        {
            ShowStatus($"저장하지 못했어요: {ex.Message}");
            return false;
        }
        finally
        {
            _savingTable = false;
        }
    }

    /// <summary>
    /// 원본에 저장할 경로를 정한다. .xls처럼 원래 형식으로 쓸 수 없으면 바꿀 확장자로 다른 이름 저장을 묻고,
    /// 저장하면 빠지는 것(차트 등)이 있으면 원본에 저장할지 한 번 묻는다. 취소하면 null.
    /// </summary>
    private string? ResolveTableSavePath()
    {
        if (_table is not { } table || _currentPath is not { } path) return null;
        if (table.SaveExtension is { } extension && !Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase))
            return AskTableSavePath(extension);
        if (table.SaveWarning is not { } warning ||
            string.Equals(_acceptedSaveWarning, path, StringComparison.OrdinalIgnoreCase)) return path;
        var answer = MessageBox.Show(this,
            $"{warning}\n원본에 그대로 저장할까요? [아니요]를 누르면 다른 이름으로 저장해요.", AppTitle,
            MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);
        switch (answer)
        {
            case MessageBoxResult.Yes:
                _acceptedSaveWarning = path;
                return path;
            case MessageBoxResult.No:
                return AskTableSavePath(Path.GetExtension(path));
            default:
                return null;
        }
    }

    private string? AskTableSavePath(string extension)
    {
        if (_currentPath is null) return null;
        extension = extension.ToLowerInvariant();
        return AskSavePath(_currentPath, extension, extension is ".xlsx" ? "엑셀 통합 문서" : $"{extension.TrimStart('.').ToUpperInvariant()} 표");
    }

    private void SaveTableAs()
    {
        if (_table is null || _currentPath is null) return;
        if (AskTableSavePath(_table.SaveExtension ?? Path.GetExtension(_currentPath)) is { } output) _ = SaveTableAsync(output);
    }

    /// <summary>
    /// 고친 표를 두고 다른 파일로 넘어가거나 창을 닫기 전에 저장할지 묻는다. 계속해도 되면 true.
    /// 저장은 화면을 멈추고 끝까지 기다린다.
    /// </summary>
    private bool ConfirmLeaveTable()
    {
        if (_table is not { IsDirty: true } table || _currentPath is null) return true;
        if (IsEditingCell) TableView.CommitEdit(DataGridEditingUnit.Row, true);
        var answer = MessageBox.Show(this, $"{Path.GetFileName(_currentPath)}에서 고친 내용을 저장할까요?", AppTitle,
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        switch (answer)
        {
            case MessageBoxResult.Yes:
                if (ResolveTableSavePath() is not { } path) return false;
                try
                {
                    _tableFormat!.Write(table.Snapshot(), path);
                    table.MarkSaved();
                    return true;
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, $"저장하지 못했어요: {ex.Message}", AppTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
                    return false;
                }
            case MessageBoxResult.No:
                return true;
            default:
                return false;
        }
    }

    private void OnUndoClick(object sender, RoutedEventArgs e) => _table?.Undo();
    private void OnRedoClick(object sender, RoutedEventArgs e) => _table?.Redo();
    private void OnAddRowClick(object sender, RoutedEventArgs e) => InsertRowsAtSelection(below: true);
    private void OnAddColumnClick(object sender, RoutedEventArgs e) => InsertColumnsAtSelection(right: true);
    private void OnSaveTableClick(object sender, RoutedEventArgs e) => _ = SaveTableAsync();
}

/// <summary>
/// 표 열. 칸에는 화면 글자("[i]")를 보여 주고, 고칠 때는 편집 상자에 칸에 든 그대로의 글자("Input[i]", 수식이면 "=…")를 넣는다.
/// 칸에 쓰는 것은 CellEditEnding에서 TableSheetEditor로 직접 해서 실행 취소 기록을 남긴다. 바인딩은 열이 편집 가능하도록
/// 양방향으로 두되, 인덱서 setter가 되돌려 쓰는 값을 무시한다.
/// </summary>
internal sealed class TableColumn : DataGridTextColumn
{
    private readonly int _index;

    public TableColumn(int index)
    {
        _index = index;
        Binding = new Binding($"[{index}]") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.Explicit };
    }

    protected override FrameworkElement GenerateEditingElement(DataGridCell cell, object dataItem)
    {
        var box = (TextBox)base.GenerateEditingElement(cell, dataItem);
        BindingOperations.SetBinding(box, TextBox.TextProperty,
            new Binding($"Input[{_index}]") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.Explicit });
        return box;
    }
}
