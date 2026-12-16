using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using ClosedXML.Excel;
using RoboaEditor.Core;

namespace RoboaEditor.Plugin.Excel;

/// <summary>
/// 엑셀 통합 문서를 읽고 쓴다. 읽은 통합 문서를 WorkbookSession으로 열어 두고, 앱에서 한 변경을 한 순서대로 거기에 적용해서
/// 계산하고 저장한다. 그래서 서식·열 너비·다른 시트는 원본 그대로 남고, 행·열을 넣고 빼면 엑셀처럼 서식과 수식 참조가 함께 옮겨진다.
/// 예전 형식 .xls는 이 PC에 엑셀이 있을 때만 .xlsx로 바꿔서 읽는다.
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

    public TableFile Read(string path)
    {
        var legacy = Path.GetExtension(path).Equals(".xls", StringComparison.OrdinalIgnoreCase);
        var bytes = legacy ? ConvertWithExcel(path) : SharedFile.ReadAllBytes(path);
        var session = new WorkbookSession(bytes);
        var sheets = session.Read(w => w.Visibility == XLWorksheetVisibility.Visible ? w.Name : $"{w.Name} (숨김)");
        var dropped = Dropped(bytes);
        return new TableFile
        {
            Sheets = sheets,
            Formatted = true,
            Format = session,
            Description = legacy ? "엑셀 97-2003에서 변환" : "엑셀",
            SaveExtension = legacy ? ".xlsx" : null,
            SaveWarning = dropped.Count == 0
                ? null
                : $"이 파일에는 {string.Join("·", dropped)}{Particle(dropped[^1])} 들어 있는데, 이 프로그램으로 저장하면 빠져요.",
        };
    }

    public void Write(TableFile table, string path) => Session(table).Save(table, path);

    public TableCalculation Calculate(TableFile table) => Session(table).Calculate(table);

    private static WorkbookSession Session(TableFile table) =>
        table.Format as WorkbookSession ?? throw new InvalidOperationException("엑셀에서 읽은 표가 아니에요");

    private static List<string> Dropped(byte[] bytes)
    {
        using var zip = new ZipArchive(new MemoryStream(bytes, writable: false), ZipArchiveMode.Read);
        var names = zip.Entries.Select(e => e.FullName).ToList();
        return DroppedParts
            .Where(p => names.Any(n => n.StartsWith(p.Prefix, StringComparison.OrdinalIgnoreCase)))
            .Select(p => p.Name)
            .ToList();
    }

    /// <summary>한글로 끝나는 낱말에 붙일 주격 조사. 받침이 있으면 "이", 없으면 "가".</summary>
    private static string Particle(string word)
    {
        var last = word[^1];
        return last is >= '가' and <= '힣' && (last - '가') % 28 != 0 ? "이" : "가";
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
