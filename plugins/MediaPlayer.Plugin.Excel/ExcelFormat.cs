using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using ClosedXML.Excel;
using MediaPlayer.Core;

namespace MediaPlayer.Plugin.Excel;

/// <summary>
/// 엑셀 통합 문서를 읽고 쓴다. 저장할 때는 원본 통합 문서를 다시 열어 앱에서 한 변경을 한 순서대로 다시 적용하므로,
/// 서식·열 너비·다른 시트는 원본 그대로 남고, 행·열을 넣고 빼면 엑셀처럼 서식과 수식 참조가 함께 옮겨진다. 예전 형식 .xls는 이 PC에 엑셀이 있을 때만 .xlsx로 바꿔서 읽는다.
/// </summary>
public sealed class ExcelFormat : ITableCalculator
{
    // ClosedXML이 읽지 못해 저장하면 빠지는 부분과, 사용자에게 알릴 이름.
    private static readonly (string Prefix, string Name)[] DroppedParts =
    [
        ("xl/charts/", "차트"),
        ("xl/chartsheets/", "차트 시트"),
        ("xl/pivotTables/", "피벗 테이블"),
        ("xl/slicers/", "슬라이서"),
        ("xl/timelines/", "시간 표시 막대"),
        ("xl/ctrlProps/", "양식 컨트롤"),
        ("xl/activeX/", "ActiveX 컨트롤"),
    ];

    public string Name => "엑셀 표";

    public IReadOnlyCollection<string> Extensions { get; } = [".xlsx", ".xls"];

    private sealed record Source(byte[] Bytes);

    public TableFile Read(string path)
    {
        var legacy = Path.GetExtension(path).Equals(".xls", StringComparison.OrdinalIgnoreCase);
        var bytes = legacy ? ConvertWithExcel(path) : File.ReadAllBytes(path);
        using var workbook = Open(bytes);
        var sheets = new List<TableSheet>();
        foreach (var worksheet in Worksheets(workbook))
        {
            var lastRow = worksheet.LastRowUsed(XLCellsUsedOptions.Contents)?.RowNumber() ?? 0;
            var lastColumn = worksheet.LastColumnUsed(XLCellsUsedOptions.Contents)?.ColumnNumber() ?? 0;
            var name = worksheet.Visibility == XLWorksheetVisibility.Visible ? worksheet.Name : $"{worksheet.Name} (숨김)";
            sheets.Add(ReadSheet(worksheet, name, lastRow, lastColumn));
        }

        var dropped = DroppedParts.Where(p => HasPart(bytes, p.Prefix)).Select(p => p.Name).ToList();
        return new TableFile
        {
            Sheets = sheets,
            Format = new Source(bytes),
            Description = legacy ? "엑셀 97-2003 (.xlsx로 저장)" : $"엑셀 · 시트 {sheets.Count}개",
            SaveExtension = legacy ? ".xlsx" : null,
            SaveWarning = dropped.Count == 0
                ? null
                : $"이 파일의 {string.Join("·", dropped)}은(는) 로보아뷰어가 저장하면 빠져요.",
        };
    }

    public void Write(TableFile table, string path)
    {
        using var workbook = Build(table);
        // 쓰다가 실패해도 원본이 깨지지 않도록 옆에 먼저 쓰고 바꿔 끼운다.
        var temp = path + ".saving";
        try
        {
            using (var stream = File.Create(temp)) workbook.SaveAs(stream);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    public List<TableSheet> Calculate(TableFile table)
    {
        using var workbook = Build(table);
        var worksheets = Worksheets(workbook);
        return table.Sheets.Select((sheet, i) =>
                ReadSheet(worksheets[i], sheet.Name, sheet.Rows.Count, sheet.Rows.Max(r => (int?)r.Count) ?? 0))
            .ToList();
    }

    private static XLWorkbook Open(byte[] bytes) => new(new MemoryStream(bytes, writable: false));

    private static List<IXLWorksheet> Worksheets(XLWorkbook workbook) => workbook.Worksheets.OrderBy(w => w.Position).ToList();

    private static bool HasPart(byte[] bytes, string prefix)
    {
        using var zip = new ZipArchive(new MemoryStream(bytes, writable: false), ZipArchiveMode.Read);
        return zip.Entries.Any(e => e.FullName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A1부터 rows행 × columns열을 칸 글자와 화면 글자로 읽는다.</summary>
    private static TableSheet ReadSheet(IXLWorksheet worksheet, string name, int rows, int columns)
    {
        var raw = new List<List<string>>(rows);
        var shown = new List<List<string>>(rows);
        for (var r = 1; r <= rows; r++)
        {
            var rawRow = new List<string>(columns);
            var shownRow = new List<string>(columns);
            for (var c = 1; c <= columns; c++)
            {
                var cell = worksheet.Cell(r, c);
                rawRow.Add(EditText(cell));
                shownRow.Add(Shown(cell));
            }
            raw.Add(rawRow);
            shown.Add(shownRow);
        }
        return new TableSheet { Name = name, Rows = raw, Shown = shown };
    }

    /// <summary>엑셀 수식 입력줄처럼, 칸을 고칠 때 보여 줄 글자.</summary>
    private static string EditText(IXLCell cell)
    {
        // 새 함수에 붙는 파일 안의 접두사(_xlfn.)는 엑셀도 보여 주지 않고, 저장할 때 ClosedXML이 다시 붙인다.
        if (cell.HasFormula) return "=" + cell.FormulaA1.Replace("_xlfn._xlws.", "").Replace("_xlfn.", "");
        var value = cell.CachedValue;
        return value.Type switch
        {
            XLDataType.Blank => "",
            XLDataType.Boolean => value.GetBoolean() ? "TRUE" : "FALSE",
            XLDataType.Number => value.GetNumber().ToString("G15", CultureInfo.CurrentCulture),
            XLDataType.DateTime => FormatDate(value.GetDateTime()),
            XLDataType.TimeSpan => FormatTime(value.GetTimeSpan()),
            _ => value.ToString(CultureInfo.CurrentCulture),
        };
    }

    private static string FormatDate(DateTime value) =>
        value.TimeOfDay == TimeSpan.Zero
            ? value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    private static string FormatTime(TimeSpan value) =>
        $"{(value < TimeSpan.Zero ? "-" : "")}{(int)Math.Abs(value.TotalHours)}:{Math.Abs(value.Minutes):00}:{Math.Abs(value.Seconds):00}";

    /// <summary>표시 형식을 적용한 화면 글자. 수식은 계산한 값을 쓰고, 계산하지 못하면 엑셀이 저장해 둔 값을 쓴다.</summary>
    private static string Shown(IXLCell cell)
    {
        var culture = CultureInfo.CurrentCulture;
        try
        {
            // 기본 날짜 형식(14, 22)은 엑셀처럼 Windows 지역 설정의 날짜 모양을 따른다.
            var value = cell.Value;
            var id = cell.Style.NumberFormat.NumberFormatId;
            if (value.Type == XLDataType.DateTime && id is 14 or 22)
            {
                var pattern = culture.DateTimeFormat.ShortDatePattern;
                return value.GetDateTime().ToString(id == 14 ? pattern : pattern + " H:mm", culture);
            }
            return cell.GetFormattedString(culture);
        }
        catch (Exception)
        {
            return cell.CachedValue.ToString(culture);
        }
    }

    /// <summary>원본 통합 문서를 열어 앱에서 한 변경을 차례로 다시 적용한다.</summary>
    private static XLWorkbook Build(TableFile table)
    {
        if (table.Format is not Source source) throw new InvalidOperationException("엑셀에서 읽은 표가 아니에요");
        var workbook = Open(source.Bytes);
        try
        {
            var worksheets = Worksheets(workbook);
            foreach (var edit in table.Edits) Apply(worksheets[edit.Sheet], edit);
            return workbook;
        }
        catch
        {
            workbook.Dispose();
            throw;
        }
    }

    private static void Apply(IXLWorksheet worksheet, TableEdit edit)
    {
        switch (edit)
        {
            case SetCellEdit e:
                SetCell(worksheet.Cell(e.Row + 1, e.Column + 1), e.Text);
                break;
            case InsertRowsEdit e:
                worksheet.Row(e.Index + 1).InsertRowsAbove(e.Count);
                break;
            case DeleteRowsEdit e:
                foreach (var (first, count) in Runs(e.Indices)) worksheet.Rows(first + 1, first + count).Delete();
                break;
            case InsertColumnsEdit e:
                worksheet.Column(e.Index + 1).InsertColumnsBefore(e.Count);
                break;
            case DeleteColumnsEdit e:
                foreach (var (first, count) in Runs(e.Indices)) worksheet.Columns(first + 1, first + count).Delete();
                break;
        }
    }

    /// <summary>오름차순 번호를 이어진 묶음으로 나눠, 지워도 앞 번호가 밀리지 않도록 뒤 묶음부터 돌려준다.</summary>
    private static IEnumerable<(int First, int Count)> Runs(IReadOnlyList<int> indices)
    {
        var runs = new List<(int, int)>();
        for (var i = 0; i < indices.Count;)
        {
            var count = 1;
            while (i + count < indices.Count && indices[i + count] == indices[i] + count) count++;
            runs.Add((indices[i], count));
            i += count;
        }
        runs.Reverse();
        return runs;
    }

    /// <summary>엑셀에 직접 입력할 때처럼 글자를 숫자·날짜·논리값·수식으로 바꿔 넣는다. 서식은 건드리지 않는다.</summary>
    private static void SetCell(IXLCell cell, string text)
    {
        var culture = CultureInfo.CurrentCulture;
        if (text.Length == 0)
            cell.Clear(XLClearOptions.Contents);
        else if (text.Length > 1 && text[0] == '=')
            cell.FormulaA1 = text[1..];
        else if (text[0] == '\'')
            cell.Value = text[1..];
        else if (cell.Style.NumberFormat.NumberFormatId == 49 || cell.Style.NumberFormat.Format == "@")
            cell.Value = text;
        else if (text.Equals("TRUE", StringComparison.OrdinalIgnoreCase) || text.Equals("FALSE", StringComparison.OrdinalIgnoreCase))
            cell.Value = text.Equals("TRUE", StringComparison.OrdinalIgnoreCase);
        else if (double.TryParse(text, NumberStyles.Float | NumberStyles.AllowThousands, culture, out var number))
            cell.Value = number;
        else if (text.EndsWith('%') &&
                 double.TryParse(text[..^1], NumberStyles.Float | NumberStyles.AllowThousands, culture, out var percent))
            cell.Value = percent / 100;
        else if (text.IndexOfAny(['-', '/', ':', '.']) > 0 && DateTime.TryParse(text, culture, DateTimeStyles.AllowWhiteSpaces, out var date))
            cell.Value = date;
        else
            cell.Value = text;
    }

    /// <summary>설치된 엑셀을 화면에 띄우지 않고 불러서 .xls를 .xlsx로 바꾼 내용을 돌려준다.</summary>
    private static byte[] ConvertWithExcel(string path)
    {
        var type = Type.GetTypeFromProgID("Excel.Application")
                   ?? throw new NotSupportedException("이 PC에는 Microsoft Excel이 없어서 .xls 파일을 열 수 없어요. Excel이 있는 PC에서 .xlsx로 저장한 뒤 열어 주세요.");
        var output = Path.Combine(Path.GetTempPath(), $"viewer-{Guid.NewGuid():N}.xlsx");
        dynamic excel = Activator.CreateInstance(type)!;
        try
        {
            excel.Visible = false;
            excel.DisplayAlerts = false;
            excel.AskToUpdateLinks = false;
            // 암호가 걸린 통합 문서에서 암호 창이 뜨지 않도록 아무 암호나 넘겨 실패하게 한다.
            dynamic workbook = excel.Workbooks.Open(path, 0, true, Type.Missing, "\u0001", "\u0001", true);
            try
            {
                const int xlOpenXmlWorkbook = 51;
                workbook.SaveAs(output, xlOpenXmlWorkbook);
            }
            finally
            {
                workbook.Close(false);
                Marshal.FinalReleaseComObject(workbook);
            }
            return File.ReadAllBytes(output);
        }
        catch (COMException ex)
        {
            throw new InvalidDataException($"Excel이 이 파일을 열지 못했어요: {ex.Message}", ex);
        }
        finally
        {
            excel.Quit();
            Marshal.FinalReleaseComObject(excel);
            File.Delete(output);
        }
    }
}
