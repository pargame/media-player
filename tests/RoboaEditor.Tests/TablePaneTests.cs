using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ClosedXML.Excel;
using RoboaEditor.App;
using RoboaEditor.Core;
using RoboaEditor.Plugin.Excel;

namespace RoboaEditor.Tests;

// 표 화면에서 도구 막대와 마우스로 하는 일. 창을 띄우지 않고 화면만 만들어 같은 이벤트를 일으킨다.
public static class TablePaneTests
{
    private sealed class Screen(ViewerPane pane)
    {
        public DataGrid Grid { get; } = (DataGrid)pane.FindName("TableView");
        public TableEditor Table => Field<TableEditor>("_table");
        public TableSheetEditor Sheet => Field<TableSheetEditor>("_sheet");

        private T Field<T>(string name) => (T)typeof(ViewerPane).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(pane)!;

        public void Settle()
        {
            pane.Measure(new Size(1300, 700));
            pane.Arrange(new Rect(0, 0, 1300, 700));
            pane.UpdateLayout();
            pane.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        }

        public void Select(string from, string? to = null)
        {
            var (a, b) = (At(from), At(to ?? from));
            Grid.SelectedCells.Clear();
            for (var r = a.Row; r <= b.Row; r++)
                for (var c = a.Column; c <= b.Column; c++) Grid.SelectedCells.Add(new DataGridCellInfo(Sheet.Rows[r], Grid.Columns[c]));
            Grid.CurrentCell = new DataGridCellInfo(Sheet.Rows[a.Row], Grid.Columns[a.Column]);
            Settle();
        }

        public string Selected => string.Join(" ", Grid.SelectedCells.Select(c => $"{TableEditor.ColumnName(c.Column.DisplayIndex)}{((TableRow)c.Item).Number}").Order());

        public void Run(string name)
        {
            var command = Field<IReadOnlyList<CommandGroup>>("_tableCommands").SelectMany(g => g.Commands).SelectMany(c => c.Items is { } items ? items.Prepend(c) : [c]).Single(c => c.Name == name);
            Check.True(command.Enabled, $"{name}을 누를 수 없어요");
            command.Run();
            Settle();
        }

        public T Find<T>(Func<T, bool> wanted) where T : DependencyObject => Below(pane).OfType<T>().First(wanted);

        private static IEnumerable<DependencyObject> Below(DependencyObject parent)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                yield return child;
                foreach (var deeper in Below(child)) yield return deeper;
            }
        }

        private static (int Row, int Column) At(string name) => (int.Parse(name[1..]) - 1, name[0] - 'A');
    }

    private static void On(Action<IXLWorksheet> fill, Action<Screen> work)
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"roboa-{Guid.NewGuid():N}.xlsx");
        using (var book = new XLWorkbook())
        {
            fill(book.AddWorksheet("시트"));
            book.SaveAs(path);
        }
        try
        {
            UiThread.Run(() =>
            {
                var pane = new ViewerPane(new PluginHost(), null);
                var opening = (Task)typeof(ViewerPane).GetMethod("OpenTableAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(pane, [new ExcelFormat(), path])!;
                while (!opening.IsCompleted) Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                opening.GetAwaiter().GetResult();
                var screen = new Screen(pane);
                screen.Settle();
                work(screen);
            });
        }
        finally
        {
            System.IO.File.Delete(path);
        }
    }

    private static void Numbers(IXLWorksheet sheet)
    {
        string[] head = ["품목", "수량", "단가"];
        for (var c = 0; c < head.Length; c++) sheet.Cell(1, c + 1).Value = head[c];
        (string, int, int)[] rows = [("사과", 3, 1200), ("배", 10, 800), ("감", 1, 5000)];
        for (var r = 0; r < rows.Length; r++) (sheet.Cell(r + 2, 1).Value, sheet.Cell(r + 2, 2).Value, sheet.Cell(r + 2, 3).Value) = (rows[r].Item1, rows[r].Item2, rows[r].Item3);
        sheet.Cell("C7").Value = "끝";
    }

    public static void 고른_칸을_합치고_풀고_합친_칸은_하나만_눌러도_모두_고른다() => On(Numbers, screen =>
    {
        screen.Select("A5", "C6");
        screen.Run("병합");
        Check.Equal(new CellRange(4, 0, 2, 3), screen.Sheet.Merges.Single());
        Check.Equal(CellAlign.Center, screen.Sheet.StyleAt(4, 0).Align);
        screen.Select("A1");
        screen.Select("B6");
        Check.Equal("A5 A6 B5 B6 C5 C6", screen.Selected);
        screen.Run("병합");
        Check.Equal(0, screen.Sheet.Merges.Count);
    });

    public static void 막대의_서식은_고른_칸에만_들어가고_실행_취소_한_번에_돌아간다() => On(Numbers, screen =>
    {
        screen.Select("A1", "C1");
        screen.Run("굵게");
        Check.True(screen.Sheet.StyleAt(0, 2).Bold && !screen.Sheet.StyleAt(1, 0).Bold);
        screen.Run("모두");
        Check.Equal(CellLine.Thin, screen.Sheet.StyleAt(0, 1).Right.Line);
        screen.Table.Undo();
        Check.Equal(CellLine.None, screen.Sheet.StyleAt(0, 1).Right.Line);
        screen.Select("B2", "C4");
        screen.Run("천 단위 쉼표");
        Check.Equal("#,##0", screen.Sheet.StyleAt(3, 2).NumberFormat);
    });

    public static void 한_칸만_고르고_정렬하면_제목_줄을_뺀_표_전체를_정렬한다() => On(Numbers, screen =>
    {
        screen.Select("B3");
        screen.Run("내림차순 정렬");
        Check.Equal("품목 배 사과 감", string.Join(" ", Enumerable.Range(0, 4).Select(r => screen.Sheet.Rows[r].Cells[0])));
        Check.Equal("끝", screen.Sheet.Rows[6].Cells[2]);
    });

    public static void 합계는_고른_숫자_아래에_넣고_한_칸이면_위의_숫자를_더한다() => On(Numbers, screen =>
    {
        screen.Select("B2", "C4");
        screen.Run("합계");
        Check.Equal("=SUM(B2:B4) =SUM(C2:C4)", $"{screen.Sheet.Rows[4].Input[1]} {screen.Sheet.Rows[4].Input[2]}");
        screen.Table.Undo();
        screen.Select("C5");
        screen.Run("평균");
        Check.Equal("=AVERAGE(C2:C4)", screen.Sheet.Rows[4].Input[2]);
    });

    public static void 머리글_사이를_끌어_바꾼_열_너비는_파일에_남을_값으로_기록된다() => On(Numbers, screen =>
    {
        var header = screen.Find<DataGridColumnHeader>(h => h.Column?.DisplayIndex == 1);
        var grip = (Thumb)header.Template.FindName("PART_RightHeaderGripper", header);
        var before = screen.Grid.Columns[1].ActualWidth;
        grip.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
        grip.RaiseEvent(new DragDeltaEventArgs(60, 0) { RoutedEvent = Thumb.DragDeltaEvent });
        grip.RaiseEvent(new DragCompletedEventArgs(60, 0, false) { RoutedEvent = Thumb.DragCompletedEvent });
        screen.Settle();
        Check.True(Math.Abs(screen.Sheet.WidthOf(1)!.Value - before - 60) < 1, $"{before} → {screen.Sheet.WidthOf(1)}");
        Check.True(screen.Table.CanUndo);
        screen.Table.Undo();
        screen.Settle();
        Check.True(Math.Abs(screen.Grid.Columns[1].ActualWidth - before) < 1, "실행 취소");
    });

    public static void 서식_복사는_다음에_고른_칸에_한_번만_입힌다() => On(Numbers, screen =>
    {
        screen.Select("A1");
        screen.Run("굵게");
        screen.Run("서식 복사 · 누르고 나서 칠할 칸을 고르세요");
        screen.Select("B2", "B3");
        var release = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent };
        screen.Grid.RaiseEvent(release);
        screen.Settle();
        Check.True(screen.Sheet.StyleAt(1, 1).Bold && screen.Sheet.StyleAt(2, 1).Bold);
        screen.Select("C2");
        screen.Grid.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent });
        screen.Settle();
        Check.True(!screen.Sheet.StyleAt(1, 2).Bold);
    });
}
