using ClosedXML.Excel;
using RoboaViewer.App;
using RoboaViewer.Core;
using RoboaViewer.Plugin.Excel;

namespace RoboaViewer.Tests;

public static class ExcelFormatTests
{
    public static void 읽으면_칸_글자와_화면_글자가_따로_온다()
    {
        using var books = new Workbooks();
        var file = books.Format.Read(books.CreateSales());
        Check.Equal(2, file.Sheets.Count);
        var sales = file.Sheets[0];
        Check.Rows([["품목", "금액", "비율"], ["사과", "1200", "25%"], ["배", "3400.5", "=B3*2"], ["합계", "=SUM(B2:B3)", ""]], sales.Rows);
        Check.Rows([["품목", "금액", "비율"], ["사과", "1,200", "25%"], ["배", "3,401", "6801"], ["합계", "4,601", ""]], sales.Shown!);
        Check.Equal("9201", file.Sheets[1].Shown![0][0]);
    }

    public static void 절반은_엑셀처럼_0에서_먼_쪽으로_반올림해_보여_준다()
    {
        using var books = new Workbooks();
        var cases = new (double Value, string Format, string Shown)[]
        {
            (0.5, "0", "1"), (2.5, "0", "3"), (-0.5, "0", "-1"), (1.25, "0.0", "1.3"), (1.005, "0.00", "1.01"),
            (0.125, "0%", "13%"), (1234.5, "#,##0", "1,235"), (1234.4, "#,##0", "1,234"), (1e15, "#,##0", "1,000,000,000,000,000"),
        };
        var file = books.Format.Read(books.Create(workbook =>
        {
            var sheet = workbook.AddWorksheet("s");
            for (var i = 0; i < cases.Length; i++)
            {
                sheet.Cell(i + 1, 1).Value = cases[i].Value;
                sheet.Cell(i + 1, 1).Style.NumberFormat.Format = cases[i].Format;
            }
        }));
        Check.Rows(cases.Select(c => new[] { c.Shown }), file.Sheets[0].Shown!);
    }

    public static void 저장해_둔_값이_있는_수식도_참조하는_칸을_고치면_다시_계산한다()
    {
        using var books = new Workbooks();
        var file = books.Format.Read(books.CreateSales(cached: true));
        var result = books.Format.Calculate(Workbooks.With(file, new SetCellEdit(0, 1, 1, "2000")));
        Check.Equal("2,000", result.Sheets[0].Shown![1][1]);
        Check.Equal("5,401", result.Sheets[0].Shown![3][1]);
        Check.Equal("10801", result.Sheets[1].Shown![0][0]);
        Check.Equal(null, result.Notice);
    }

    public static void 입력한_글자를_엑셀처럼_숫자_백분율_시간_날짜로_읽는다()
    {
        using var books = new Workbooks();
        var path = books.Create(workbook =>
        {
            var sheet = workbook.AddWorksheet("s");
            sheet.Cell("A1").Value = "x";
            sheet.Cell("B1").Style.NumberFormat.Format = "0%";
            sheet.Cell("B2").Style.NumberFormat.Format = "@";
        });
        var file = books.Format.Read(path);
        var inputs = new[] { "1,200", "25%", "12:30", "2026-3-4", "3/4", "1.2.3", "010-1234-5678", "TRUE", "'0123", "NaN", "1e999", "Infinity", "0.5" };
        var edits = inputs.Select((text, i) => (TableEdit)new SetCellEdit(0, i, 0, text))
            // 백분율 칸에 30을 넣으면 30%, 글자 서식 칸에 넣은 숫자는 글자.
            .Append(new SetCellEdit(0, 0, 1, "30"))
            .Append(new SetCellEdit(0, 1, 1, "007"))
            .ToList();
        var result = books.Format.Calculate(Workbooks.With(file, edits)).Sheets[0];
        var year = DateTime.Today.Year;
        Check.Rows(
            [["1200"], ["25%"], ["12:30:00"], ["2026-03-04"], [$"{year}-03-04"], ["1.2.3"], ["010-1234-5678"], ["TRUE"], ["0123"], ["NaN"], ["1e999"], ["Infinity"], ["0.5"]],
            result.Rows.Select(r => r.Take(1)));
        Check.Equal("30%", result.Rows[0][1]);
        Check.Equal("30%", result.Shown![0][1]);
        Check.Equal("007", result.Rows[1][1]);

        var saved = books.PathOf("typed.xlsx");
        books.Format.Write(Workbooks.With(file, edits), saved);
        using var workbook = new XLWorkbook(saved);
        var cells = workbook.Worksheet(1);
        Check.Equal(XLDataType.Number, cells.Cell("A1").DataType);
        Check.Equal(0.25, cells.Cell("A2").GetDouble());
        Check.Equal(XLDataType.TimeSpan, cells.Cell("A3").DataType);
        Check.Equal(XLDataType.DateTime, cells.Cell("A4").DataType);
        Check.Equal(XLDataType.Text, cells.Cell("A6").DataType);
        Check.Equal(XLDataType.Boolean, cells.Cell("A8").DataType);
        Check.Equal(XLDataType.Text, cells.Cell("A9").DataType);
        Check.Equal(XLDataType.Text, cells.Cell("A10").DataType);
        Check.Equal(0.3, cells.Cell("B1").GetDouble());
        Check.Equal(XLDataType.Text, cells.Cell("B2").DataType);
    }

    public static void 칸에_넣을_수_없는_글자도_막히지_않고_글자로_들어간다()
    {
        using var books = new Workbooks();
        var file = books.Format.Read(books.CreateSales());
        var edits = new TableEdit[] { new SetCellEdit(0, 1, 0, new string('가', 40000)), new SetCellEdit(0, 1, 1, "NaN") };
        var result = books.Format.Calculate(Workbooks.With(file, edits));
        Check.Equal(32767, result.Sheets[0].Rows[1][0].Length);
        Check.Equal("NaN", result.Sheets[0].Rows[1][1]);
        books.Format.Write(Workbooks.With(file, edits), books.PathOf("long.xlsx"));
    }

    public static void 문법이_틀린_수식은_글자로_넣고_알려_주며_다른_수식은_계속_계산한다()
    {
        using var books = new Workbooks();
        var file = books.Format.Read(books.CreateSales());
        var bad = new SetCellEdit(0, 0, 3, "=1+");
        var result = books.Format.Calculate(Workbooks.With(file, bad, new SetCellEdit(0, 1, 1, "2000")));
        Check.Equal("=1+", result.Sheets[0].Rows[0][3]);
        Check.Equal("=1+", result.Sheets[0].Shown![0][3]);
        Check.Equal("5,401", result.Sheets[0].Shown![3][1]);
        Check.True(result.Notice is { } notice && notice.Contains("D1"));

        var saved = books.PathOf("bad.xlsx");
        books.Format.Write(Workbooks.With(file, bad), saved);
        using var workbook = new XLWorkbook(saved);
        Check.True(!workbook.Worksheet(1).Cell("D1").HasFormula);
    }

    public static void 닫는_괄호가_빠진_수식은_채워서_넣는다()
    {
        using var books = new Workbooks();
        var file = books.Format.Read(books.CreateSales());
        var result = books.Format.Calculate(Workbooks.With(file,
            new SetCellEdit(0, 0, 3, "=SUM(B2:B3"), new SetCellEdit(0, 1, 3, "=ROUND(SUM(B2:B3),0"), new SetCellEdit(0, 2, 3, "=\"(\"&A2")));
        Check.Rows([["=SUM(B2:B3)"], ["=ROUND(SUM(B2:B3),0)"], ["=\"(\"&A2"]], result.Sheets[0].Rows.Take(3).Select(r => r.Skip(3)));
        Check.Rows([["4600.5"], ["4601"], ["(사과"]], result.Sheets[0].Shown!.Take(3).Select(r => r.Skip(3)));
        Check.Equal(null, result.Notice);
    }

    public static void 순환_참조가_되는_수식은_글자로_넣고_다른_수식은_계속_계산한다()
    {
        using var books = new Workbooks();
        var file = books.Format.Read(books.CreateSales());
        var edits = new TableEdit[] { new SetCellEdit(0, 0, 3, "=D2"), new SetCellEdit(0, 1, 3, "=D1+B4"), new SetCellEdit(0, 1, 1, "2000") };
        var result = books.Format.Calculate(Workbooks.With(file, edits));
        Check.Equal("=D2", result.Sheets[0].Rows[0][3]);
        Check.Equal("=D1+B4", result.Sheets[0].Shown![1][3]);
        Check.Equal("5,401", result.Sheets[0].Shown![3][1]);

        var rejected = books.Format.Calculate(Workbooks.With(books.Format.Read(books.CreateSales()), edits.Take(2)));
        Check.True(rejected.Notice is { } notice && notice.Contains("D2"));
        // 자기 자신을 넣은 범위로 복사해도 순환이므로 글자가 된다.
        var copied = books.Format.Calculate(Workbooks.With(books.Format.Read(books.CreateSales()), new CopyCellEdit(0, 1, 1, 0, 3, 1)));
        Check.Equal("=SUM(B0:B1)", copied.Sheets[0].Rows[1][1].Replace("#REF!", "B0:B1"));

        var saved = books.PathOf("cycle.xlsx");
        books.Format.Write(Workbooks.With(file, edits), saved);
        using var workbook = new XLWorkbook(saved);
        Check.True(workbook.Worksheet(1).Cell("D1").HasFormula);
        Check.True(!workbook.Worksheet(1).Cell("D2").HasFormula);
    }

    public static void 원본에_계산하지_못하는_수식이_있으면_저장돼_있던_값을_보여_주고_알린다()
    {
        using var books = new Workbooks();
        var path = books.Create(workbook =>
        {
            var sheet = workbook.AddWorksheet("s");
            sheet.Cell("A1").Value = 1;
            sheet.Cell("A2").FormulaA1 = "A3";
            sheet.Cell("A3").FormulaA1 = "A2";
            sheet.Cell("B1").FormulaA1 = "A1*2";
        }, cached: false);
        var file = books.Format.Read(path);
        var result = books.Format.Calculate(Workbooks.With(file, new SetCellEdit(0, 0, 2, "x")));
        Check.Equal("#계산 불가", result.Sheets[0].Shown![1][0]);
        Check.True(result.Notice is not null);
        books.Format.Write(Workbooks.With(file, new SetCellEdit(0, 0, 2, "x")), books.PathOf("kept.xlsx"));
        using var workbook = new XLWorkbook(books.PathOf("kept.xlsx"));
        Check.Equal("A3", workbook.Worksheet(1).Cell("A2").FormulaA1);
        Check.Equal("x", workbook.Worksheet(1).Cell("C1").GetString());
    }

    public static void 행과_열을_넣고_빼면_수식_참조와_서식이_함께_옮겨진다()
    {
        using var books = new Workbooks();
        var file = books.Format.Read(books.CreateSales());
        var edits = new TableEdit[]
        {
            new InsertRowsEdit(0, 1, 1),
            new SetCellEdit(0, 1, 0, "귤"),
            new SetCellEdit(0, 1, 1, "500"),
            new InsertColumnsEdit(0, 0, 1),
            new DeleteRowsEdit(0, [3]),
        };
        var table = Workbooks.With(file, edits);
        var result = books.Format.Calculate(table);
        // 엑셀처럼, 범위의 첫 행 위에 넣은 행은 합계 범위에 들어가지 않는다.
        Check.Rows([["", "품목", "금액", "비율"], ["", "귤", "500", ""], ["", "사과", "1200", "25%"], ["", "합계", "=SUM(C3)", ""]], result.Sheets[0].Rows);
        Check.Equal("1,200", result.Sheets[0].Shown![3][2]);
        Check.Equal("=매출!C4*2", result.Sheets[1].Rows[0][0]);
        Check.Equal("2400", result.Sheets[1].Shown![0][0]);

        var saved = books.PathOf("moved.xlsx");
        books.Format.Write(table, saved);
        using var workbook = new XLWorkbook(saved);
        var sheet = workbook.Worksheet("매출");
        Check.True(sheet.Cell("B1").Style.Font.Bold);
        Check.Equal(XLColor.Yellow, sheet.Cell("B1").Style.Fill.BackgroundColor);
        Check.Equal(30d, sheet.Column("B").Width);
        Check.Equal("SUM(C3)", sheet.Cell("C4").FormulaA1);
        Check.Equal("#,##0", sheet.Cell("C3").Style.NumberFormat.Format);
    }

    public static void 지운_행과_열을_가리키던_참조는_엑셀처럼_REF_오류가_되거나_남은_범위로_줄어든다()
    {
        using var books = new Workbooks();
        string[] formulas = ["B3", "$B$3+1", "SUM(B2:B4)", "SUM(B3:B5)", "SUM(B2:B3)", "SUM(B3:B4)", "B5", "SUM(B:B)", "SUM(3:4)", "'표'!B3*2", "SUM(표!B4:B6)", "\"B3\"&B2"];
        string Build(bool other) => books.Create(workbook =>
        {
            var sheet = workbook.AddWorksheet("표");
            for (var r = 1; r <= 6; r++) sheet.Cell(r, 2).Value = r;
            var host = other ? workbook.AddWorksheet("다른 시트") : sheet;
            for (var i = 0; i < formulas.Length; i++)
                host.Cell(10 + i, 6).FormulaA1 = other && !formulas[i].Contains('표') ? "0" : formulas[i];
        }, name: other ? "other.xlsx" : "same.xlsx");

        // 3~4행을 지운다. 수식은 10행부터 있어서 두 줄 올라간다.
        var rows = books.Format.Calculate(Workbooks.With(books.Format.Read(Build(false)), new DeleteRowsEdit(0, [2, 3]))).Sheets[0];
        Check.Rows(
            [["=#REF!"], ["=#REF!+1"], ["=SUM(B2)"], ["=SUM(B3)"], ["=SUM(B2)"], ["=SUM(#REF!)"], ["=B3"], ["=SUM(B:B)"], ["=SUM(#REF!)"],
                ["=#REF!*2"], ["=SUM(표!B3:B4)"], ["=\"B3\"&B2"]],
            rows.Rows.Skip(7).Select(r => r.Skip(5)));
        Check.Equal("2", rows.Shown![9][5]);
        Check.Equal("5", rows.Shown![10][5]);
        Check.Equal("#REF!", rows.Shown![7][5]);

        var elsewhere = books.Format.Calculate(Workbooks.With(books.Format.Read(Build(true)), new DeleteRowsEdit(0, [2, 3]))).Sheets[1];
        Check.Equal("=#REF!*2", elsewhere.Rows[18][5]);
        Check.Equal("=SUM(표!B3:B4)", elsewhere.Rows[19][5]);

        // 열도 같다. B열을 지우면 B열만 가리키던 참조는 오류가 되고, B~C 범위는 남은 열로 줄어든다.
        var path = books.Create(workbook =>
        {
            var sheet = workbook.AddWorksheet("s");
            sheet.Cell("A1").Value = 1;
            sheet.Cell("B1").Value = 2;
            sheet.Cell("C1").Value = 3;
            sheet.Cell("E1").FormulaA1 = "B1*2";
            sheet.Cell("E2").FormulaA1 = "SUM(B1:C1)";
            sheet.Cell("E3").FormulaA1 = "SUM(A1:B1)";
            sheet.Cell("E4").FormulaA1 = "C1";
        }, name: "columns.xlsx");
        var columns = books.Format.Calculate(Workbooks.With(books.Format.Read(path), new DeleteColumnsEdit(0, [1]))).Sheets[0];
        Check.Rows([["=#REF!*2"], ["=SUM(B1)"], ["=SUM(A1)"], ["=B1"]], columns.Rows.Select(r => r.Skip(3)));
        Check.Rows([["#REF!"], ["3"], ["1"], ["3"]], columns.Shown!.Select(r => r.Skip(3)));
    }

    public static void 저장한_파일에는_수식_결과가_함께_들어간다()
    {
        using var books = new Workbooks();
        var file = books.Format.Read(books.CreateSales(cached: false));
        var saved = books.PathOf("saved.xlsx");
        books.Format.Write(Workbooks.With(file, new SetCellEdit(0, 1, 1, "2000")), saved);
        var xml = Workbooks.SheetXml(saved);
        Check.True(xml.Contains("<x:f>SUM(B2:B3)</x:f><x:v>5400.5</x:v>"), xml);
        // 저장한 뒤에도 같은 표를 이어서 고치고 다시 저장할 수 있다.
        var again = Workbooks.With(file, new SetCellEdit(0, 1, 1, "2000"), new SetCellEdit(0, 2, 1, "1"));
        Check.Equal("2,001", books.Format.Calculate(again).Sheets[0].Shown![3][1]);
        books.Format.Write(again, saved);
        Check.True(Workbooks.SheetXml(saved).Contains("<x:f>SUM(B2:B3)</x:f><x:v>2001</x:v>"));
    }

    public static void 칸을_복사하면_수식의_상대_참조가_옮겨지고_값은_종류_그대로_간다()
    {
        using var books = new Workbooks();
        var file = books.Format.Read(books.CreateSales());
        var edits = new TableEdit[]
        {
            // C3(=B3*2)을 C2와 D4에, 백분율 칸 C2는 덮어쓰기 전에 E1에, 시트 2의 수식을 시트 1에.
            new CopyCellEdit(0, 0, 4, 0, 1, 2),
            new CopyCellEdit(0, 1, 2, 0, 2, 2),
            new CopyCellEdit(0, 3, 3, 0, 2, 2),
            new CopyCellEdit(0, 0, 5, 0, 0, 0),
            new CopyCellEdit(0, 1, 5, 0, 3, 3),
        };
        var result = books.Format.Calculate(Workbooks.With(file, edits)).Sheets[0];
        Check.Equal("25%", result.Rows[0][4]);
        Check.Equal("25%", result.Shown![0][4]);
        Check.Equal("=B2*2", result.Rows[1][2]);
        Check.Equal("2400", result.Shown![1][2]);
        Check.Equal("=C4*2", result.Rows[3][3]);
        Check.Equal("품목", result.Rows[0][5]);
        Check.Equal("=E2*2", result.Rows[1][5]);
    }

    public static void 늘어난_변경만_적용한_결과가_처음부터_다시_적용한_결과와_같다()
    {
        using var books = new Workbooks();
        var path = books.CreateSales();
        var random = new Random(20260101);
        var texts = new[] { "1", "250", "=B2+1", "=SUM(B2:B3)", "글자", "", "10%", "=A1&\"x\"", "=1+", "=D1", "2026-01-05" };
        for (var round = 0; round < 40; round++)
        {
            var file = books.Format.Read(path);
            var edits = new List<TableEdit>();
            var (rows, columns) = (4, 3);
            for (var step = 0; step < 14; step++)
            {
                switch (random.Next(10))
                {
                    case 0 when rows < 8:
                        edits.Add(new InsertRowsEdit(0, random.Next(rows + 1), 1));
                        rows++;
                        break;
                    case 1 when rows > 2:
                        edits.Add(new DeleteRowsEdit(0, [random.Next(rows)]));
                        rows--;
                        break;
                    case 2 when columns < 6:
                        edits.Add(new InsertColumnsEdit(0, random.Next(columns + 1), 1));
                        columns++;
                        break;
                    case 3 when columns > 2:
                        edits.Add(new DeleteColumnsEdit(0, [random.Next(columns)]));
                        columns--;
                        break;
                    case 4:
                        edits.Add(new CopyCellEdit(0, random.Next(rows), random.Next(columns), 0, random.Next(rows), random.Next(columns)));
                        break;
                    // 실행 취소: 마지막 변경을 뺀다.
                    case 5 when edits.Count > 0:
                        edits.RemoveAt(edits.Count - 1);
                        (rows, columns) = Shape(Workbooks.With(file, edits));
                        break;
                    default:
                        edits.Add(new SetCellEdit(0, random.Next(rows), random.Next(columns), texts[random.Next(texts.Length)]));
                        break;
                }
                var table = Workbooks.With(file, edits);
                var incremental = books.Format.Calculate(table);
                var fresh = books.Format.Read(path);
                var replayed = books.Format.Calculate(Workbooks.With(fresh, edits));
                var label = $"{round}회차 {step}번째 변경 뒤 [{string.Join(", ", edits.Select(Describe))}]";
                for (var s = 0; s < 2; s++)
                {
                    Check.Rows(replayed.Sheets[s].Rows, incremental.Sheets[s].Rows, $"{label} 시트 {s} 칸 글자");
                    Check.Rows(replayed.Sheets[s].Shown!, incremental.Sheets[s].Shown!, $"{label} 시트 {s} 화면 글자");
                }
            }
        }

        static (int Rows, int Columns) Shape(TableFile table) => (table.Sheets[0].Rows.Count, table.Sheets[0].Rows[0].Count);

        static string Describe(TableEdit edit) => edit switch
        {
            SetCellEdit e => $"{TableEditor.ColumnName(e.Column)}{e.Row + 1}←'{e.Text}'",
            CopyCellEdit e => $"{TableEditor.ColumnName(e.Column)}{e.Row + 1}←복사 {TableEditor.ColumnName(e.SourceColumn)}{e.SourceRow + 1}",
            InsertRowsEdit e => $"{e.Index + 1}행 앞에 넣기",
            DeleteRowsEdit e => $"{e.Indices[0] + 1}행 지우기",
            InsertColumnsEdit e => $"{TableEditor.ColumnName(e.Index)}열 앞에 넣기",
            DeleteColumnsEdit e => $"{TableEditor.ColumnName(e.Indices[0])}열 지우기",
            _ => edit.ToString(),
        };
    }

    public static void 계산_결과로_준_목록은_다음_계산에서_바뀌지_않는다()
    {
        using var books = new Workbooks();
        var file = books.Format.Read(books.CreateSales());
        var first = books.Format.Calculate(Workbooks.With(file, new SetCellEdit(0, 1, 1, "2000")));
        var before = first.Sheets[0].Shown!.Select(r => r.ToList()).ToList();
        books.Format.Calculate(Workbooks.With(file, new SetCellEdit(0, 1, 1, "2000"), new SetCellEdit(0, 2, 1, "1")));
        Check.Rows(before, first.Sheets[0].Shown!);
    }

    public static void 차트가_든_파일은_저장하면_빠진다고_알린다()
    {
        using var books = new Workbooks();
        var path = books.CreateSales();
        using (var zip = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Update))
        {
            zip.CreateEntry("xl/charts/chart1.xml");
            zip.CreateEntry("xl/pivotTables/pivotTable1.xml");
        }
        Check.Equal("이 파일에는 차트·피벗 테이블이 들어 있는데, 이 프로그램으로 저장하면 빠져요.", new ExcelFormat().Read(path).SaveWarning);
        Check.Equal(null, books.Format.Read(books.CreateSales()).SaveWarning);
    }
}
