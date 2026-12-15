using System.IO;
using System.IO.Compression;
using ClosedXML.Excel;
using MediaPlayer.Core;
using MediaPlayer.Plugin.Excel;

namespace MediaPlayer.Tests;

/// <summary>점검에 쓸 통합 문서를 임시 폴더에 만들고, 형식에 변경 목록을 넘기는 일을 줄여 준다.</summary>
internal sealed class Workbooks : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("viewer-tests-").FullName;

    public ExcelFormat Format { get; } = new();

    public string PathOf(string name) => Path.Combine(_folder, name);

    /// <summary>build로 채운 통합 문서를 저장한다. cached면 엑셀이 저장한 파일처럼 수식 결과를 함께 써 둔다.</summary>
    public string Create(Action<XLWorkbook> build, bool cached = true, string name = "book.xlsx")
    {
        var path = PathOf(name);
        using var workbook = new XLWorkbook();
        build(workbook);
        workbook.SaveAs(path, new SaveOptions { EvaluateFormulasBeforeSaving = cached });
        return path;
    }

    /// <summary>금액 표 하나와 그 합계를 가져다 쓰는 요약 시트.</summary>
    public string CreateSales(bool cached = true) => Create(workbook =>
    {
        var sales = workbook.AddWorksheet("매출");
        sales.Cell("A1").Value = "품목";
        sales.Cell("B1").Value = "금액";
        sales.Cell("C1").Value = "비율";
        sales.Cell("A1").Style.Font.Bold = true;
        sales.Cell("A1").Style.Fill.BackgroundColor = XLColor.Yellow;
        sales.Column("A").Width = 30;
        sales.Cell("A2").Value = "사과";
        sales.Cell("B2").Value = 1200;
        sales.Cell("A3").Value = "배";
        sales.Cell("B3").Value = 3400.5;
        sales.Range("B2:B4").Style.NumberFormat.Format = "#,##0";
        sales.Cell("C2").Value = 0.25;
        sales.Cell("C2").Style.NumberFormat.Format = "0%";
        sales.Cell("A4").Value = "합계";
        sales.Cell("B4").FormulaA1 = "SUM(B2:B3)";
        sales.Cell("C3").FormulaA1 = "B3*2";
        var summary = workbook.AddWorksheet("요약");
        summary.Cell("A1").FormulaA1 = "매출!B4*2";
    }, cached);

    public static TableFile With(TableFile file, params TableEdit[] edits) => With(file, (IEnumerable<TableEdit>)edits);

    /// <summary>앱이 넘기는 것처럼, 읽은 표에 변경 목록과 그 변경으로 달라진 표 모양을 담는다.</summary>
    public static TableFile With(TableFile file, IEnumerable<TableEdit> edits)
    {
        var list = edits.ToList();
        var shapes = file.Sheets.Select(s => (Rows: s.Rows.Count, Columns: s.Rows.Max(r => (int?)r.Count) ?? 0)).ToList();
        foreach (var edit in list)
        {
            var (rows, columns) = shapes[edit.Sheet];
            shapes[edit.Sheet] = edit switch
            {
                SetCellEdit e => (Math.Max(rows, e.Row + 1), Math.Max(columns, e.Column + 1)),
                CopyCellEdit e => (Math.Max(rows, e.Row + 1), Math.Max(columns, e.Column + 1)),
                InsertRowsEdit e => (rows + e.Count, columns),
                DeleteRowsEdit e => (rows - e.Indices.Count, columns),
                InsertColumnsEdit e => (rows, columns + e.Count),
                DeleteColumnsEdit e => (rows, columns - e.Indices.Count),
                _ => (rows, columns),
            };
        }
        return new TableFile
        {
            Sheets = shapes.Select((s, i) => new TableSheet
            {
                Name = file.Sheets[i].Name,
                Rows = Enumerable.Range(0, s.Rows).Select(_ => Enumerable.Repeat("", s.Columns).ToList()).ToList(),
            }).ToList(),
            Format = file.Format,
            Description = file.Description,
            SaveExtension = file.SaveExtension,
            SaveWarning = file.SaveWarning,
            Edits = list,
        };
    }

    public static string SheetXml(string path, int sheet = 1)
    {
        using var zip = ZipFile.OpenRead(path);
        using var reader = new StreamReader(zip.GetEntry($"xl/worksheets/sheet{sheet}.xml")!.Open());
        return reader.ReadToEnd();
    }

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); }
        catch (IOException) { }
    }
}
