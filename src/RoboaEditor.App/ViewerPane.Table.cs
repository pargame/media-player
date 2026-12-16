using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RoboaEditor.Core;

namespace RoboaEditor.App;

/// <summary>CSV·엑셀 표 파일을 엑셀처럼 고치는 화면. 여기는 열기·시트·다시 계산·저장을 다루고, 칸을 고르고 고치는 일은 MainWindow.TableEdit.cs에 있다.</summary>
public partial class ViewerPane
{
    // 칸을 고친 뒤 이만큼 더 고치지 않으면 수식을 다시 계산한다.
    private static readonly TimeSpan RecalculateDelay = TimeSpan.FromMilliseconds(300);
    private Task? _recalculation;

    private TableEditor? _table;
    private TableSheetEditor? _sheet;
    private ITableFormat? _tableFormat;
    private bool _savingTable;
    // 원본에 저장하면 빠지는 것이 있다는 알림에 사용자가 그래도 저장하겠다고 답한 경로.
    private string? _acceptedSaveWarning;
    private DispatcherTimer? _recalculateTimer;
    private int _recalculateVersion;
    // 형식이 마지막 계산에서 알려 준 것(계산하지 못한 수식 등). 상태 줄에 보여 준다.
    private string? _tableNotice;
    // 시트마다 마지막으로 있던 칸. 시트를 오갈 때 그 자리로 돌아간다.
    private readonly Dictionary<TableSheetEditor, (int Row, int Column)> _sheetCursors = [];

    private async Task OpenTableAsync(ITableFormat format, string path)
    {
        var version = BeginOpen(path);
        var wasEmpty = _kind == MediaKind.None;
        using var busy = BusyOpening(path);
        try
        {
            var file = await Task.Run(() => format.Read(path));
            if (version != _openVersion) return;

            _video?.Stop();
            ClearImageContent();
            ShowAsCurrent(path);
            var editor = new TableEditor(file);
            _table = editor;
            _tableFormat = format;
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
            if (wasEmpty) Motion.FadeIn(TableHost);
        }
        catch (Exception ex)
        {
            if (version == _openVersion) FailOpen($"표를 열지 못했어요: {ex.Message}");
        }
    }

    private void ShowSheet(TableSheetEditor sheet)
    {
        if (_sheet == sheet) return;
        CommitTableInput();
        if (_sheet is { } previous) _sheetCursors[previous] = CurrentPosition();
        _sheet = sheet;
        if (SheetTabs.SelectedItem != sheet) SheetTabs.SelectedItem = sheet;
        // 탭이 화면 밖에 있으면 보이는 자리로 끌어온다.
        SheetTabs.ScrollIntoView(sheet);
        BuildTableColumns();
        TableView.ItemsSource = sheet.Rows;
        UpdateTableUi();
        var (row, column) = _sheetCursors.GetValueOrDefault(sheet);
        _ = Dispatcher.BeginInvoke(() => FocusCell(row, column), DispatcherPriority.Loaded);
    }

    /// <summary>칸이나 수식 입력줄에 치고 있던 글자를 표에 넣는다. 저장하거나 시트·파일을 옮기기 전에 부른다.</summary>
    private void CommitTableInput()
    {
        if (IsEditingCell) TableView.CommitEdit(DataGridEditingUnit.Row, true);
        CommitFormulaBox();
    }

    /// <summary>시트 탭 위에서 휠을 굴리면 탭 줄을 가로로 넘긴다.</summary>
    private void OnSheetTabsWheel(object sender, MouseWheelEventArgs e)
    {
        if (FindChild<ScrollViewer>(SheetTabs) is not { ScrollableWidth: > 0 } scroller) return;
        scroller.ScrollToHorizontalOffset(scroller.HorizontalOffset - e.Delta);
        e.Handled = true;
    }

    private static T? FindChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T found) return found;
            if (FindChild<T>(child) is { } deeper) return deeper;
        }
        return null;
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
                await (_recalculation = RecalculateAsync());
            };
        }
        _recalculateTimer.Stop();
        _recalculateTimer.Start();
    }

    /// <summary>고친 뒤 미뤄 둔 수식 계산을 지금 끝낸다. 표를 읽어 가는 쪽이 계산이 끝난 값을 보게 한다.</summary>
    private async Task FinishRecalculateAsync()
    {
        if (_recalculateTimer is { IsEnabled: true } timer)
        {
            timer.Stop();
            _recalculation = RecalculateAsync();
        }
        if (_recalculation is { } running) await running;
    }

    private async Task RecalculateAsync()
    {
        if (_table is not { } table || _tableFormat is not ITableCalculator calculator) return;
        var version = _recalculateVersion;
        var snapshot = table.Snapshot();
        using var busy = Busy("수식을 다시 계산하는 중이에요");
        try
        {
            var result = await Task.Run(() => calculator.Calculate(snapshot));
            if (_table != table || version != _recalculateVersion) return;
            table.ApplyCalculated(result.Sheets);
            if (result.Notice != _tableNotice)
            {
                _tableNotice = result.Notice;
                if (result.Notice is { } notice) ShowStatus(notice);
            }
            UpdateFormulaBar();
            QueueSelectionSummary();
            UpdateTableUi();
        }
        catch (Exception ex)
        {
            if (_table == table) ShowStatus($"수식을 계산하지 못했어요: {ex.Message}");
        }
    }

    /// <summary>칸을 고르고 화면에 보이게 한다. 키보드 포커스는 옮기지 않는다.</summary>
    private void SelectCell(int row, int column)
    {
        if (_sheet is not { Rows.Count: > 0 } sheet || TableView.Columns.Count == 0) return;
        var item = sheet.Rows[Math.Clamp(row, 0, sheet.Rows.Count - 1)];
        var target = TableView.Columns[Math.Clamp(column, 0, TableView.Columns.Count - 1)];
        TableView.ScrollIntoView(item, target);
        var info = new DataGridCellInfo(item, target);
        TableView.SelectedCells.Clear();
        TableView.SelectedCells.Add(info);
        TableView.CurrentCell = info;
    }

    // 칸에 키보드 포커스가 있어야 바로 글자를 쳐서 고치고 방향키로 옮겨 다닐 수 있다.
    private void FocusCell(int row, int column)
    {
        if (_sheet is not { Rows.Count: > 0 } sheet || TableView.Columns.Count == 0) return;
        row = Math.Clamp(row, 0, sheet.Rows.Count - 1);
        column = Math.Clamp(column, 0, TableView.Columns.Count - 1);
        SelectCell(row, column);
        // AI가 표를 여는 동안 채팅에 치던 글이 표로 들어가지 않게 한다.
        if (Shell?.TypingInChat == true) return;
        TableView.UpdateLayout();
        if (TableView.ItemContainerGenerator.ContainerFromIndex(row) is DataGridRow container &&
            TableView.Columns[column].GetCellContent(container)?.Parent is DataGridCell cell)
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
        _acceptedSaveWarning = null;
        _tableNotice = null;
        _selectionSummary = null;
        _copied = null;
        _formulaTarget = null;
        _sheetCursors.Clear();
        TableView.ItemsSource = null;
        TableView.Columns.Clear();
        SheetTabs.ItemsSource = null;
        SheetTabs.Visibility = Visibility.Collapsed;
        FormulaBox.Text = "";
        CellNameText.Text = "";
        FindBox.Text = "";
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
        if (_header != marked) SetHeader(marked);
        SetDefaultStatus(DescribeFile(_currentPath, table.Description, table.Sheets.Count > 1 ? sheet.Name : null,
            $"{sheet.Rows.Count}행 × {sheet.ColumnCount}열", _selectionSummary, table.IsDirty ? "저장 안 함" : null, _tableNotice));
        UpdateFormulaBar();
    }

    private bool IsEditingCell => Keyboard.FocusedElement is TextBox box && IsInside(box, TableView);

    // 칸 편집 상자, 수식 입력줄, 찾기 상자 어디든 글자를 치고 있는지.
    private bool IsTypingInTable => Keyboard.FocusedElement is TextBox box && IsInside(box, TableHost);

    private static bool IsInside(DependencyObject element, DependencyObject container)
    {
        for (var current = element; current is not null; current = VisualTreeHelper.GetParent(current))
            if (current == container) return true;
        return false;
    }

    /// <summary>표를 보고 있을 때의 키. 처리했으면 true. 글자를 치고 있을 때는 글자 입력에 쓰이는 키를 건드리지 않는다.</summary>
    private bool HandleTableKey(KeyEventArgs e)
    {
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        var typing = IsTypingInTable;
        switch (e.Key)
        {
            case Key.O when ctrl: ShowOpenDialog(); return true;
            case Key.S when ctrl && shift: SaveTableAs(); return true;
            case Key.P when ctrl: Print(); return true;
            case Key.S when ctrl:
                CommitTableInput();
                Dispatcher.BeginInvoke(() => _ = SaveTableAsync());
                return true;
            case Key.F when ctrl: FocusFindBox(); return true;
            case Key.F3: FindInTable(forward: !shift); return true;
            case Key.Z when ctrl && !typing: _table?.Undo(); return true;
            case Key.Y when ctrl && !typing: _table?.Redo(); return true;
            // 고른 칸이 네모 한 덩어리가 아니면 DataGrid가 하는 기본 복사에 맡긴다.
            case Key.C when ctrl && !typing: return CopySelection(cut: false);
            case Key.X when ctrl && !typing: return CopySelection(cut: true);
            case Key.V when ctrl && !typing: PasteIntoTable(); return true;
            case Key.D when ctrl && !typing: FillSelection(down: true); return true;
            case Key.R when ctrl && !typing: FillSelection(down: false); return true;
            case Key.Delete when !typing: ClearSelectedCells(); return true;
            case Key.OemPlus or Key.Add when ctrl && !typing: InsertRowsAtSelection(below: true); return true;
            case Key.OemMinus or Key.Subtract when ctrl && !typing: DeleteSelectedRows(); return true;
            case Key.F11: RequestFullscreen(); return true;
            case Key.Escape when _fullscreen && !typing: RequestFullscreen(); return true;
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

    /// <summary>표를 저장한다. target을 주지 않으면 원본에 저장하되, 원본 형식으로 쓸 수 없거나 빠지는 것이 있으면 먼저 묻는다.</summary>
    private async Task<bool> SaveTableAsync(string? target = null)
    {
        if (_table is not { } table || _tableFormat is not { } format || _currentPath is null || _savingTable) return false;
        if ((target ?? ResolveTableSavePath()) is not { } path) return false;
        var snapshot = table.Snapshot();
        _savingTable = true;
        using var busy = Busy($"{Path.GetFileName(path)} 저장하는 중이에요");
        try
        {
            await Task.Run(() => format.Write(snapshot, path));
            if (_table != table) return true;
            _currentPath = path;
            // 빠지는 것이 있다는 알림은 한 번 답했거나 다른 이름으로 저장한 뒤에는 다시 묻지 않는다.
            _acceptedSaveWarning = path;
            table.MarkSaved();
            FinishDraft();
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
        var answer = MessageBox.Show(Host,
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
        if (_table is null || _currentPath is null) return true;
        CommitTableInput();
        if (_table is not { IsDirty: true } table) return true;
        var answer = MessageBox.Show(Host, LeaveQuestion(_currentPath), AppTitle,
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        switch (answer)
        {
            case MessageBoxResult.Yes:
                if (ResolveTableSavePath() is not { } path) return false;
                try
                {
                    _tableFormat!.Write(table.Snapshot(), path);
                    table.MarkSaved();
                    if (_draft) _currentPath = path;
                    FinishDraft();
                    return true;
                }
                catch (Exception ex)
                {
                    MessageBox.Show(Host, $"저장하지 못했어요: {ex.Message}", AppTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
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
    private void OnSaveTableClick(object sender, RoutedEventArgs e)
    {
        CommitTableInput();
        _ = SaveTableAsync();
    }
}

/// <summary>
/// 표 열. 칸에는 화면 글자("[i]")를 보여 주고, 고칠 때는 편집 상자에 칸에 든 그대로의 글자("Input[i]", 수식이면 "=…")를 넣는다.
/// 숫자로 읽히는 화면 글자는 엑셀처럼 오른쪽에 붙인다.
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

    protected override FrameworkElement GenerateElement(DataGridCell cell, object dataItem)
    {
        var text = (TextBlock)base.GenerateElement(cell, dataItem);
        BindingOperations.SetBinding(text, TextBlock.TextAlignmentProperty,
            new Binding($"[{_index}]") { Mode = BindingMode.OneWay, Converter = NumberAlignment.Instance });
        return text;
    }

    protected override FrameworkElement GenerateEditingElement(DataGridCell cell, object dataItem)
    {
        var box = (TextBox)base.GenerateEditingElement(cell, dataItem);
        BindingOperations.SetBinding(box, TextBox.TextProperty,
            new Binding($"Input[{_index}]") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.Explicit });
        return box;
    }
}

internal sealed class NumberAlignment : IValueConverter
{
    public static NumberAlignment Instance { get; } = new();

    public object Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
        value is string text && TableText.TryParseNumber(text, out _) ? TextAlignment.Right : TextAlignment.Left;

    public object ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
        Binding.DoNothing;
}
