using ClosedXML.Excel;
using RoboaEditor.App;
using RoboaEditor.App.Automation;
using RoboaEditor.Core;
using RoboaEditor.Plugin.Excel;

namespace RoboaEditor.Tests;

// 앱이 고친 서식·병합·정렬·시트가 저장한 파일과 칸마다 같은지.
public static class TableFormatTests
{
    private static string Temp() => System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"roboa-{Guid.NewGuid():N}.xlsx");

    private static void WithBook(Action<IXLWorkbook> fill, Action<TableEditor, Func<TableEditor>> body)
    {
        var (source, saved) = (Temp(), Temp());
        try
        {
            using (var book = new XLWorkbook())
            {
                fill(book);
                book.SaveAs(source);
            }
            var format = new ExcelFormat();
            var table = new TableEditor(format.Read(source));
            body(table, () =>
            {
                // 앱은 고칠 때마다 다시 계산한 글자를 받아 넣는다.
                table.ApplyCalculated(format.Calculate(table.Snapshot()).Sheets);
                format.Write(table.Snapshot(), saved);
                return new TableEditor(new ExcelFormat().Read(saved));
            });
        }
        finally
        {
            System.IO.File.Delete(source);
            System.IO.File.Delete(saved);
        }
    }

    private static void Same(TableEditor expected, TableEditor actual, string when)
    {
        Check.Equal(string.Join("|", expected.Sheets.Select(s => s.Name)), string.Join("|", actual.Sheets.Select(s => s.Name)), when);
        foreach (var (a, b) in expected.Sheets.Zip(actual.Sheets))
        {
            // 저장한 파일은 빈 줄과 빈 열을 담지 않으므로 겹치는 데까지만 본다.
            for (var r = 0; r < Math.Min(a.Rows.Count, b.Rows.Count); r++)
                for (var c = 0; c < Math.Min(a.ColumnCount, b.ColumnCount); c++)
                {
                    var at = $"{when}: {a.Name}!{TableEditor.ColumnName(c)}{r + 1}";
                    Check.Equal(a.Rows[r].Cells[c], b.Rows[r].Cells[c], at);
                    Check.Equal(a.StyleAt(r, c), b.StyleAt(r, c), at);
                }
            string Order(TableSheetEditor s) => string.Join(" ", s.Merges.OrderBy(m => (m.Top, m.Left)));
            Check.Equal(Order(a), Order(b), $"{when}: {a.Name}의 병합");
            for (var c = 0; c < Math.Min(a.ColumnCount, b.ColumnCount); c++)
                Check.True(a.WidthOf(c) is { } w ? b.WidthOf(c) is { } x && Math.Abs(w - x) < 1 : b.WidthOf(c) is null, $"{when}: {TableEditor.ColumnName(c)}열 너비 {a.WidthOf(c)} {b.WidthOf(c)}");
        }
    }

    private static void Fill(IXLWorkbook book)
    {
        var sheet = book.AddWorksheet("매출");
        string[] head = ["품목", "수량", "단가", "금액"];
        for (var c = 0; c < head.Length; c++) sheet.Cell(1, c + 1).Value = head[c];
        (string, int, int)[] rows = [("사과", 3, 1200), ("배", 10, 800), ("감", 1, 5000), ("귤", 7, 300)];
        for (var r = 0; r < rows.Length; r++)
        {
            sheet.Cell(r + 2, 1).Value = rows[r].Item1;
            sheet.Cell(r + 2, 2).Value = rows[r].Item2;
            sheet.Cell(r + 2, 3).Value = rows[r].Item3;
            sheet.Cell(r + 2, 4).FormulaA1 = $"B{r + 2}*C{r + 2}";
        }
        sheet.Range("A1:D1").Style.Font.SetBold().Fill.SetBackgroundColor(XLColor.FromTheme(XLThemeColor.Accent1, 0.6)).Border.SetBottomBorder(XLBorderStyleValues.Medium);
        sheet.Cell("A3").Style.Font.SetFontColor(XLColor.Red).Font.SetFontSize(16);
        sheet.Column(1).Width = 24;
        book.AddWorksheet("요약").Cell("A1").FormulaA1 = "SUM(매출!D2:D5)";
    }

    public static void 서식과_병합과_정렬을_고쳐_저장하면_다시_연_것과_칸마다_같다()
    {
        WithBook(Fill, (table, reopen) =>
        {
            var sheet = table.Sheets[0];
            Check.True(sheet.StyleAt(0, 0) is { Bold: true, Fill: not null, Bottom.Line: CellLine.Medium }, "읽은 서식");
            Check.Equal("#FF0000", sheet.StyleAt(2, 0).Color!);
            Check.True(sheet.WidthOf(0) is > 150 and < 190, $"A열 너비 {sheet.WidthOf(0)}");
            Same(table, reopen(), "그대로");

            sheet.SetStyle(new(1, 1, 4, 3), new() { NumberFormat = "#,##0", Align = CellAlign.Right, Italic = true, Color = "#1E88E5", Fill = "#FFF59D", Font = "맑은 고딕", Size = 14, Wrap = true, Vertical = CellVertical.Center });
            sheet.SetBorder(new(1, 0, 4, 4), BorderPlace.All, new(CellLine.Thin));
            sheet.SetBorder(new(1, 0, 4, 4), BorderPlace.Outside, new(CellLine.Thick, "#E53935"));
            Same(table, reopen(), "서식");
            Check.True(sheet.Sort(new(1, 0, 4, 4), 1, descending: true));
            Same(table, reopen(), "정렬");
            Check.Equal("배,귤,사과,감", string.Join(",", sheet.Rows.Skip(1).Take(4).Select(r => r.Cells[0])));
            sheet.InsertRows(0, 2);
            sheet.SetCell(0, 1, "제목");
            sheet.Merge(new(0, 0, 2, 4));
            Check.Equal("제목", sheet.Rows[0].Cells[0]);
            sheet.SetColumnWidth(2, 120);
            sheet.InsertColumns(1, 1);
            Same(table, reopen(), "병합과 행·열");
            Check.Equal(new CellRange(0, 0, 2, 5), sheet.Merges.Single());
            sheet.DeleteRows([1]);
            sheet.DeleteColumns([1, 4]);
            Same(table, reopen(), "지우기");
            sheet.CopyCell(8, 0, sheet, 1, 0);
            sheet.SetStyle(new(1, 0, 1, 2), new() { Clear = true });
            Same(table, reopen(), "복사와 지운 서식");
            while (table.CanUndo) table.Undo();
            Same(table, reopen(), "모두 실행 취소");
            Check.True(sheet.Merges.Count == 0 && sheet.ColumnCount == 4);
            while (table.CanRedo) table.Redo();
            Same(table, reopen(), "모두 다시 실행");
        });
    }

    public static void 정렬하면_수식은_자기_줄을_따라가고_합친_칸이_있으면_정렬하지_않는다()
    {
        WithBook(Fill, (table, reopen) =>
        {
            var sheet = table.Sheets[0];
            sheet.Sort(new(1, 0, 4, 4), 2, descending: false);
            var again = reopen().Sheets[0];
            Check.Equal("귤,300,=B2*C2,2100", string.Join(",", again.Rows[1].Cells[0], again.Rows[1].Cells[2], again.Rows[1].Cells[3], again.Rows[1][3]));
            sheet.Merge(new(1, 0, 2, 1));
            Check.True(!sheet.Sort(new(1, 0, 4, 4), 2, descending: true));
        });
    }

    public static void 시트를_넣고_이름을_바꾸고_지우면_파일에도_그렇게_된다()
    {
        WithBook(Fill, (table, reopen) =>
        {
            var added = table.AddSheet(1);
            added.SetCell(0, 0, "=매출!A2");
            table.RenameSheet(table.Sheets[0], "매출표");
            Check.Equal("매출표|Sheet3|요약", string.Join("|", reopen().Sheets.Select(s => s.Name)));
            Check.Equal("사과", reopen().Sheets[1].Rows[0][0]);
            Check.True(table.SheetNameProblem("매출표") is not null && table.SheetNameProblem("a/b") is not null && table.SheetNameProblem("새 이름") is null);
            table.DeleteSheet(table.Sheets[2]);
            Check.Equal("매출표|Sheet3", string.Join("|", reopen().Sheets.Select(s => s.Name)));
            table.Undo();
            table.Undo();
            Same(table, reopen(), "시트 실행 취소");
        });
    }

    public static void AI가_서식과_병합과_정렬과_시트를_고치면_파일에도_그렇게_된다() => WithBook(Fill, (table, reopen) =>
    {
        static System.Text.Json.JsonElement Json(string json) => System.Text.Json.JsonDocument.Parse(json).RootElement.Clone();
        var (notes, touched) = TableDocument.Edit(table, table.Sheets[0], Json("""
            [{"op":"sort","range":"A2:D5","column":"C","descending":true},
             {"op":"format","range":"A1:D1","fill":"#1F4E79","color":"#FFFFFF","bold":true,"align":"center","border":"all"},
             {"op":"format","range":"C2:D5","number_format":"#,##0"},
             {"op":"merge","range":"A7:D7"},
             {"op":"column_width","column":"B","width":120},
             {"op":"add_sheet","name":"메모"},
             {"op":"set_cells","sheet":"메모","cell":"A1","value":"새 시트"},
             {"op":"rename_sheet","sheet":"요약","name":"합계"}]
            """));
        Check.Equal(8, notes.Count);
        Check.True(touched is not null);
        var sheet = table.Sheets[0];
        Check.Equal("감", sheet.Rows[1].Cells[0]);
        Check.Equal("#1F4E79", sheet.StyleAt(0, 0).Fill);
        Check.Equal(CellLine.Thin, sheet.StyleAt(0, 1).Bottom.Line);
        Check.Equal(new CellRange(6, 0, 1, 4), sheet.Merges.Single());
        Check.Equal("매출|합계|메모", string.Join("|", table.Sheets.Select(s => s.Name)));
        Same(table, reopen(), "AI가 고친 것");
        // 여러 고치기도 실행 취소 한 번에 되돌아간다.
        table.Undo();
        Check.Equal("매출|요약", string.Join("|", table.Sheets.Select(s => s.Name)));
        Check.Equal("사과", table.Sheets[0].Rows[1].Cells[0]);
        Check.Equal(0, table.Sheets[0].Merges.Count);
    });

    public static void AI가_시트를_넣으면_그_시트를_보여_주고_지우면_보여_줄_시트를_비운다() => WithBook(Fill, (table, _) =>
    {
        static System.Text.Json.JsonElement Json(string json) => System.Text.Json.JsonDocument.Parse(json).RootElement.Clone();
        Check.Equal("메모", TableDocument.Edit(table, table.Sheets[0], Json("""[{"op":"add_sheet","name":"메모"}]""")).Item2?.Name);
        Check.True(TableDocument.Edit(table, table.Sheets[0], Json("""[{"op":"delete_sheet","sheet":"메모"}]""")).Item2 is null);
        Check.Equal(2, table.Sheets.Count);
    });

    public static void 소수_자릿수를_표시_형식에서_늘리고_줄인다()
    {
        Check.Equal("0.0", ViewerPane.ShiftDecimals("", 1));
        Check.Equal("#,##0.00", ViewerPane.ShiftDecimals("#,##0.0", 1));
        Check.Equal("#,##0", ViewerPane.ShiftDecimals("#,##0.0", -1));
        Check.Equal("#,##0", ViewerPane.ShiftDecimals("#,##0", -1));
        Check.Equal("0.0%", ViewerPane.ShiftDecimals("0%", 1));
        Check.Equal("#,##0.0;-#,##0.0", ViewerPane.ShiftDecimals("#,##0;-#,##0", 1));
    }

    public static void 화면에_나오지_않는_조건부_서식과_그림도_서식을_고쳐_저장하면_남는다()
    {
        var (source, saved) = (Temp(), Temp());
        try
        {
            using (var book = new XLWorkbook())
            {
                Fill(book);
                var sheet = book.Worksheet(1);
                sheet.Range("B2:B5").AddConditionalFormat().WhenGreaterThan(5).Fill.SetBackgroundColor(XLColor.Pink);
                var dot = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
                sheet.AddPicture(new System.IO.MemoryStream(dot)).MoveTo(sheet.Cell("F2"));
                book.SaveAs(source);
            }
            var format = new ExcelFormat();
            var table = new TableEditor(format.Read(source));
            table.Sheets[0].SetStyle(new CellRange(0, 0, 2, 2), new() { Italic = true });
            table.Sheets[0].Sort(new CellRange(1, 0, 4, 4), 1, descending: true);
            format.Write(table.Snapshot(), saved);
            using var after = new XLWorkbook(saved);
            Check.Equal(1, after.Worksheet(1).ConditionalFormats.Count());
            Check.Equal(1, after.Worksheet(1).Pictures.Count);
            Check.True(after.Worksheet(1).Cell("A1").Style.Font.Italic);
        }
        finally
        {
            System.IO.File.Delete(source);
            System.IO.File.Delete(saved);
        }
    }

    public static void 큰_표도_서식까지_읽는_데_오래_걸리지_않는다()
    {
        WithBook(book =>
        {
            var sheet = book.AddWorksheet("큰 표");
            for (var r = 1; r <= 5000; r++)
                for (var c = 1; c <= 20; c++)
                {
                    sheet.Cell(r, c).Value = r * c;
                    if (c % 3 == 0) sheet.Cell(r, c).Style.NumberFormat.Format = "#,##0";
                }
        }, (table, reopen) =>
        {
            Check.Equal(5000, table.Sheets[0].Rows.Count);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            table.Sheets[0].SetStyle(new(0, 0, 5000, 20), new() { Bold = true });
            Check.True(clock.ElapsedMilliseconds < 1000, $"10만 칸 굵게 {clock.ElapsedMilliseconds}ms");
            clock.Restart();
            var again = reopen();
            Check.True(again.Sheets[0].StyleAt(4999, 19).Bold && clock.Elapsed.TotalSeconds < 15, $"저장하고 다시 열기 {clock.Elapsed.TotalSeconds:0.0}초");
            System.Console.WriteLine($"      저장하고 다시 열기 {clock.Elapsed.TotalSeconds:0.0}초");
        });
    }
}
