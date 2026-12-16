using System.Collections.Concurrent;
using System.Globalization;
using ClosedXML.Excel;
using ClosedXML.Excel.CalcEngine;
using ExcelNumberFormat;

namespace RoboaEditor.Plugin.Excel;

/// <summary>칸과 글자 사이를 오간다. 칸을 고칠 때 보여 줄 글자, 화면에 보일 글자, 입력한 글자를 칸에 넣는 규칙.</summary>
internal static class CellText
{
    // 엑셀이 칸 하나에 담는 글자 수의 한도.
    private const int MaxLength = 32767;
    private const int TextFormatId = 49;

    // 파일에 형식 글자 없이 번호만 적히는 기본 숫자 표시 형식.
    private static readonly Dictionary<int, string> BuiltInNumberFormats = new()
    {
        [1] = "0", [2] = "0.00", [3] = "#,##0", [4] = "#,##0.00", [9] = "0%", [10] = "0.00%", [11] = "0.00E+00",
        [37] = "#,##0 ;(#,##0)", [38] = "#,##0 ;[Red](#,##0)", [39] = "#,##0.00;(#,##0.00)", [40] = "#,##0.00;[Red](#,##0.00)",
        [48] = "##0.0E+0",
    };

    private static readonly Dictionary<int, string> BuiltInDateFormats = new()
    {
        [14] = "yyyy-mm-dd", [15] = "d-mmm-yy", [16] = "d-mmm", [17] = "mmm-yy", [18] = "h:mm AM/PM", [19] = "h:mm:ss AM/PM",
        [20] = "h:mm", [21] = "h:mm:ss", [22] = "yyyy-mm-dd h:mm", [45] = "mm:ss", [46] = "[h]:mm:ss", [47] = "mm:ss.0", [49] = "@",
    };

    private static readonly ConcurrentDictionary<string, NumberFormat> NumberFormats = new();

    private static readonly string[] TimeFormats = [@"h\:mm", @"h\:mm\:ss"];

    private static readonly string[] DateFormats =
    [
        "yyyy-M-d", "yyyy/M/d", "M/d", "M-d", "yyyy년 M월 d일", "M월 d일",
        "yyyy-M-d H:mm", "yyyy-M-d H:mm:ss", "yyyy/M/d H:mm", "yyyy/M/d H:mm:ss",
    ];

    /// <summary>엑셀 수식 입력줄처럼, 칸을 고칠 때 보여 줄 글자.</summary>
    public static string Input(IXLCell cell)
    {
        // 새 함수에 붙는 파일 안의 접두사(_xlfn.)는 엑셀도 보여 주지 않고, 저장할 때 ClosedXML이 다시 붙인다.
        if (cell.HasFormula) return "=" + cell.FormulaA1.Replace("_xlfn._xlws.", "").Replace("_xlfn.", "");
        var culture = CultureInfo.CurrentCulture;
        var value = cell.CachedValue;
        return value.Type switch
        {
            XLDataType.Blank => "",
            XLDataType.Boolean => value.GetBoolean() ? "TRUE" : "FALSE",
            XLDataType.Number when IsPercent(cell) => (value.GetNumber() * 100).ToString("G15", culture) + "%",
            XLDataType.Number => value.GetNumber().ToString("G15", culture),
            XLDataType.DateTime => FormatDate(value.GetDateTime()),
            XLDataType.TimeSpan => FormatTime(value.GetTimeSpan()),
            _ => value.ToString(culture),
        };
    }

    /// <summary>표시 형식을 적용한 화면 글자. 수식 칸은 이미 계산해 둔 값을 쓴다.</summary>
    public static string Shown(IXLCell cell)
    {
        var culture = CultureInfo.CurrentCulture;
        // 기본 날짜 형식(14, 22)은 엑셀처럼 Windows 지역 설정의 날짜 모양을 따른다.
        var value = cell.CachedValue;
        if (value.Type is XLDataType.Text or XLDataType.Blank) return cell.GetFormattedString(culture);
        var style = cell.Style.NumberFormat;
        var id = style.NumberFormatId;
        if (value.Type == XLDataType.DateTime && id is 14 or 22)
        {
            var pattern = culture.DateTimeFormat.ShortDatePattern;
            return value.GetDateTime().ToString(id == 14 ? pattern : pattern + " H:mm", culture);
        }
        if (value.Type == XLDataType.Number && NumberFormatOf(style) is { } format)
            return format.Format(AwayFromTie(value.GetNumber()), culture);
        return cell.GetFormattedString(culture);
    }

    /// <summary>표시 형식을 글자로 돌려준다. 일반이면 빈 글자다.</summary>
    public static string FormatOf(IXLNumberFormat style) => !string.IsNullOrEmpty(style.Format) ? style.Format
        : BuiltInNumberFormats.TryGetValue(style.NumberFormatId, out var builtIn) ? builtIn
        : BuiltInDateFormats.GetValueOrDefault(style.NumberFormatId, "");

    private static NumberFormat? NumberFormatOf(IXLNumberFormat style)
    {
        var text = !string.IsNullOrEmpty(style.Format) ? style.Format
            : BuiltInNumberFormats.TryGetValue(style.NumberFormatId, out var builtIn) ? builtIn
            : null;
        if (text is null) return null;
        var format = NumberFormats.GetOrAdd(text, t => new NumberFormat(t));
        return format.IsValid && !format.IsDateTimeFormat && !format.IsTimeSpanFormat ? format : null;
    }

    /// <summary>
    /// 표시 형식 라이브러리는 딱 절반인 값을 짝수 쪽으로 반올림해서 3400.5를 "3,400"으로 보여 준다. 엑셀은 유효 숫자 15자리로 본 값을
    /// 0에서 먼 쪽으로 반올림하므로("3,401"), 15자리로 맞춘 뒤 표시에는 드러나지 않는 가장 작은 폭만큼 0에서 멀어지게 해 둔다.
    /// </summary>
    private static double AwayFromTie(double value)
    {
        if (value == 0 || !double.IsFinite(value)) return value;
        var rounded = double.Parse(value.ToString("G15", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        return rounded > 0 ? Math.BitIncrement(rounded) : Math.BitDecrement(rounded);
    }

    /// <summary>
    /// 엑셀에 직접 입력할 때처럼 글자를 숫자·백분율·시간·날짜·논리값·수식으로 바꿔 넣는다. 표시 형식이 따로 없는 칸에
    /// 백분율·시간·날짜를 넣으면 엑셀처럼 그 표시 형식을 주고, 그 밖의 서식은 건드리지 않는다.
    /// 어떤 글자가 와도 실패하지 않고, 칸에 넣을 수 없는 것은 글자로 넣는다.
    /// "="로 시작하는데 수식으로 쓸 수 없어서 글자로 넣었으면 false를 돌려준다.
    /// </summary>
    public static bool Set(IXLCell cell, string text, Func<string, bool> isValidFormula)
    {
        if (text.Length == 0)
        {
            cell.Clear(XLClearOptions.Contents);
            return true;
        }
        try
        {
            if (text.Length <= MaxLength && TrySetTyped(cell, text, isValidFormula)) return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
        }
        SetText(cell, text);
        return !(text[0] == '=' && text.Length > 1);
    }

    /// <summary>글자 그대로 넣는다. 엑셀이 칸 하나에 담는 글자 수를 넘으면 잘라 넣는다.</summary>
    public static void SetText(IXLCell cell, string text) => cell.Value = text.Length > MaxLength ? text[..MaxLength] : text;

    private static bool TrySetTyped(IXLCell cell, string text, Func<string, bool> isValidFormula)
    {
        var culture = CultureInfo.CurrentCulture;
        const NumberStyles number = NumberStyles.Float | NumberStyles.AllowThousands;
        if (text[0] == '=' && text.Length > 1)
        {
            // 계산하지 못하는 수식을 넣으면 그 통합 문서의 다른 수식까지 계산하지 못하게 되므로 글자로 둔다.
            // 닫는 괄호만 빠졌으면 엑셀처럼 채워 준다.
            var formula = text[1..];
            if (!isValidFormula(formula))
            {
                formula = CloseParentheses(formula);
                if (formula is null || !isValidFormula(formula)) return false;
            }
            cell.FormulaA1 = formula;
        }
        else if (text[0] == '\'')
            cell.Value = text[1..];
        else if (cell.Style.NumberFormat.NumberFormatId == TextFormatId || cell.Style.NumberFormat.Format == "@")
            return false;
        else if (text.Equals("TRUE", StringComparison.OrdinalIgnoreCase) || text.Equals("FALSE", StringComparison.OrdinalIgnoreCase))
            cell.Value = text.Equals("TRUE", StringComparison.OrdinalIgnoreCase);
        else if (double.TryParse(text, number, culture, out var value) && double.IsFinite(value))
            // 백분율 칸에 1 이상을 넣으면 엑셀처럼 퍼센트로 본다(30 → 30%).
            cell.Value = IsPercent(cell) && Math.Abs(value) >= 1 ? value / 100 : value;
        else if (text.EndsWith('%') && double.TryParse(text[..^1], number, culture, out var percent) && double.IsFinite(percent))
        {
            cell.Value = percent / 100;
            // 시간·날짜는 ClosedXML이 표시 형식을 주지만 백분율은 주지 않는다.
            if (IsGeneral(cell)) cell.Style.NumberFormat.NumberFormatId = percent == Math.Truncate(percent) ? 9 : 10;
        }
        else if (TimeSpan.TryParseExact(text.Trim(), TimeFormats, CultureInfo.InvariantCulture, out var time))
            cell.Value = time;
        else if (DateTime.TryParseExact(text, DateFormats, culture, DateTimeStyles.AllowWhiteSpaces, out var date))
            cell.Value = date;
        else
            return false;
        return true;
    }

    /// <summary>다른 칸의 내용과 서식을 복사한다. 수식은 상대 참조를 옮긴 만큼 고치고, 값은 종류 그대로 넣는다.</summary>
    public static void Copy(IXLCell source, IXLCell target)
    {
        if (source.Address.Equals(target.Address) && source.Worksheet == target.Worksheet) return;
        if (source.HasFormula) target.FormulaR1C1 = source.FormulaR1C1;
        else if (source.CachedValue.IsBlank) target.Clear(XLClearOptions.Contents);
        else target.Value = source.CachedValue;

        // 엑셀에서 붙여 넣을 때처럼 서식도 함께 옮긴다.
        target.Style = source.Style;
    }

    /// <summary>
    /// 수식을 빈 통합 문서의 칸에 넣어 계산해 보고, 문법이 맞고 ClosedXML이 계산할 수 있는 수식인지 돌려준다.
    /// 없는 시트·이름을 참조하는 것은 오류 값이 될 뿐이므로 쓸 수 있는 수식이다.
    /// 계산이 예외로 끝났으면 그 통합 문서는 다시 쓰면 안 되므로 reusable이 false다.
    /// </summary>
    public static bool IsValidFormula(IXLCell scratch, string formula, out bool reusable)
    {
        reusable = false;
        try
        {
            scratch.FormulaA1 = formula;
            _ = scratch.Value;
            scratch.Clear();
            reusable = true;
            return true;
        }
        catch (InvalidOperationException)
        {
            // 시험하는 칸 자신을 참조해서 순환이 된 것이다. 실제 칸에서 순환인지는 넣은 뒤에 따로 본다.
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return false;
        }
    }

    /// <summary>따옴표 밖에서 닫히지 않은 괄호 수만큼 닫는 괄호를 붙인다. 붙일 것이 없으면 null.</summary>
    private static string? CloseParentheses(string formula)
    {
        var open = 0;
        var quoted = false;
        foreach (var c in formula)
        {
            if (c == '"') quoted = !quoted;
            else if (!quoted && c == '(') open++;
            else if (!quoted && c == ')') open--;
        }
        return open > 0 && !quoted ? formula + new string(')', open) : null;
    }

    private static bool IsGeneral(IXLCell cell)
    {
        var format = cell.Style.NumberFormat;
        return format.NumberFormatId == 0 && string.IsNullOrEmpty(format.Format);
    }

    private static bool IsPercent(IXLCell cell)
    {
        var format = cell.Style.NumberFormat;
        return format.NumberFormatId is 9 or 10 || format.Format.Contains('%');
    }

    private static string FormatDate(DateTime value) =>
        value.TimeOfDay == TimeSpan.Zero
            ? value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    private static string FormatTime(TimeSpan value) =>
        $"{(value < TimeSpan.Zero ? "-" : "")}{(int)Math.Abs(value.TotalHours)}:{Math.Abs(value.Minutes):00}:{Math.Abs(value.Seconds):00}";
}
