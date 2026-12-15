using System.IO;
using RoboaViewer.App;
using RoboaViewer.Core;
using RoboaViewer.Plugin.Csv;

namespace RoboaViewer.Tests;

public static class TableEditorTests
{
    private static TableFile Plain(params string[][] rows) => new()
    {
        Sheets = [new TableSheet { Name = "t", Rows = rows.Select(r => r.ToList()).ToList() }],
    };

    public static void 고친_것은_한_순서대로_변경_목록에_남고_실행_취소하면_빠진다()
    {
        var editor = new TableEditor(Plain(["a", "b"], ["c", "d"]));
        var sheet = editor.Sheets[0];
        sheet.SetCell(0, 0, "x");
        sheet.InsertRows(1, 1);
        editor.Batch(() =>
        {
            sheet.SetCell(1, 0, "y");
            sheet.SetCell(1, 1, "z");
        });
        Check.Rows([["x", "b"], ["y", "z"], ["c", "d"]], editor.Snapshot().Sheets[0].Rows);
        Check.Equal(4, editor.Snapshot().Edits.Count);
        Check.True(editor.Snapshot().Edits[1] is InsertRowsEdit { Index: 1, Count: 1 });

        editor.Undo();
        Check.Rows([["x", "b"], ["", ""], ["c", "d"]], editor.Snapshot().Sheets[0].Rows);
        Check.Equal(2, editor.Snapshot().Edits.Count);
        editor.Redo();
        Check.Equal(4, editor.Snapshot().Edits.Count);
        // 같은 변경은 다시 물어도 같은 객체로 넘긴다. 형식이 앞서 받은 목록과 견주어 늘어난 것만 적용할 수 있어야 한다.
        Check.True(ReferenceEquals(editor.Snapshot().Edits[0], editor.Snapshot().Edits[0]));
    }

    public static void 표_밖에_넣으면_거기까지_늘리고_한_번에_되돌린다()
    {
        var editor = new TableEditor(Plain(["a"]));
        editor.Sheets[0].SetCell(2, 2, "x");
        Check.Rows([["a", "", ""], ["", "", ""], ["", "", "x"]], editor.Snapshot().Sheets[0].Rows);
        editor.Undo();
        Check.Rows([["a"]], editor.Snapshot().Sheets[0].Rows);
        Check.True(!editor.IsDirty);
    }

    public static void 칸_복사는_원본_칸의_글자를_넣고_복사_변경으로_남는다()
    {
        var editor = new TableEditor(Plain(["=A2", "b"], ["c", "d"]));
        editor.Sheets[0].CopyCell(1, 1, editor.Sheets[0], 0, 0);
        Check.Rows([["=A2", "b"], ["c", "=A2"]], editor.Snapshot().Sheets[0].Rows);
        Check.True(editor.Snapshot().Edits is [CopyCellEdit { Row: 1, Column: 1, SourceRow: 0, SourceColumn: 0 }]);
        editor.Undo();
        Check.Rows([["=A2", "b"], ["c", "d"]], editor.Snapshot().Sheets[0].Rows);
    }

    public static void 엑셀_표를_앱에서_고친_결과가_저장한_파일과_같다()
    {
        using var books = new Workbooks();
        var editor = new TableEditor(books.Format.Read(books.CreateSales()));
        var (sales, summary) = (editor.Sheets[0], editor.Sheets[1]);
        sales.SetCell(1, 1, "2,000");
        sales.InsertRows(1, 1);
        sales.CopyCell(1, 2, sales, 3, 2);
        sales.DeleteColumns([0]);
        editor.Undo();
        summary.SetCell(1, 0, "=A1+1");
        editor.ApplyCalculated(books.Format.Calculate(editor.Snapshot()).Sheets);

        var shown = editor.Snapshot();
        Check.Rows([["품목", "금액", "비율"], ["", "", "=B2*2"], ["사과", "2000", "25%"], ["배", "3400.5", "=B4*2"], ["합계", "=SUM(B3:B4)", ""]], shown.Sheets[0].Rows);
        Check.Equal("5,401", sales.Rows[4][1]);
        Check.Equal("10802", summary.Rows[1][0]);

        var saved = books.PathOf("edited.xlsx");
        books.Format.Write(editor.Snapshot(), saved);
        var reread = books.Format.Read(saved);
        Check.Rows(shown.Sheets[0].Rows, reread.Sheets[0].Rows);
        Check.Rows(shown.Sheets[1].Rows, reread.Sheets[1].Rows);
        Check.Rows(sales.Rows.Select(r => Enumerable.Range(0, sales.ColumnCount).Select(c => r[c])), reread.Sheets[0].Shown!);
    }

    public static void 다른_프로그램이_고치려고_열어_둔_파일도_읽는다()
    {
        using var books = new Workbooks();
        var excel = books.CreateSales();
        var csv = books.PathOf("held.csv");
        File.WriteAllText(csv, "이름,값\r\n가,1\r\n");
        // 엑셀은 파일을 쓰기로 열고 다른 프로그램에는 읽기만 허용해 둔다.
        using var heldExcel = new FileStream(excel, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        using var heldCsv = new FileStream(csv, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        Check.Equal(2, books.Format.Read(excel).Sheets.Count);
        Check.Equal("가", new CsvFormat().Read(csv).Sheets[0].Rows[1][0]);
    }

    public static void CSV는_고친_칸_글자를_그대로_쓰고_인코딩과_구분자를_지킨다()
    {
        using var books = new Workbooks();
        var path = books.PathOf("t.csv");
        File.WriteAllBytes(path, [0xEF, 0xBB, 0xBF, .. "이름;값\r\n가;1\r\n"u8]);
        var format = new CsvFormat();
        var editor = new TableEditor(format.Read(path));
        editor.Sheets[0].SetCell(1, 1, "a;b");
        editor.Sheets[0].CopyCell(2, 0, editor.Sheets[0], 1, 0);
        format.Write(editor.Snapshot(), path);
        Check.Equal("﻿이름;값\r\n가;\"a;b\"\r\n가;\r\n", new string(System.Text.Encoding.UTF8.GetChars(File.ReadAllBytes(path))));
    }
}
