using System.Globalization;
using System.Text;

namespace MediaPlayer.App;

/// <summary>표의 칸 글자를 다루는 규칙. 클립보드에 주고받는 글과, 글자를 숫자로 읽는 법.</summary>
public static class TableText
{
    /// <summary>
    /// 엑셀·구글 시트가 클립보드에 넣는 글(탭으로 칸, 줄바꿈으로 행)을 칸으로 나눈다.
    /// 칸 안에 탭·줄바꿈·따옴표가 있으면 큰따옴표로 감싸고 따옴표는 두 번 써서 온다.
    /// </summary>
    public static List<List<string>> ParseClipboard(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var i = 0;
        while (i < text.Length)
        {
            if (field.Length == 0 && text[i] == '"' && ClosingQuote(text, i) is var (content, next))
            {
                field.Append(content);
                i = next;
                continue;
            }
            var c = text[i++];
            if (c == '\t')
            {
                row.Add(field.ToString());
                field.Clear();
            }
            else if (c is '\n' or '\r')
            {
                if (c == '\r' && i < text.Length && text[i] == '\n') i++;
                row.Add(field.ToString());
                field.Clear();
                rows.Add(row);
                row = [];
            }
            else field.Append(c);
        }
        // 마지막 줄 끝의 줄바꿈은 빈 행으로 치지 않는다.
        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            rows.Add(row);
        }
        return rows;
    }

    /// <summary>
    /// start의 여는 따옴표에서 시작하는 칸이 따옴표로 닫히고 바로 칸·행이 끝나면, 그 안의 글자와 닫는 따옴표 다음 자리를 돌려준다.
    /// 그렇지 않으면 따옴표를 글자로 봐야 하므로 null.
    /// </summary>
    private static (string Content, int Next)? ClosingQuote(string text, int start)
    {
        var content = new StringBuilder();
        for (var i = start + 1; i < text.Length; i++)
        {
            if (text[i] != '"')
            {
                content.Append(text[i]);
                continue;
            }
            if (i + 1 < text.Length && text[i + 1] == '"')
            {
                content.Append('"');
                i++;
                continue;
            }
            var closed = i + 1 == text.Length || text[i + 1] is '\t' or '\n' or '\r';
            return closed ? (content.ToString(), i + 1) : null;
        }
        return null;
    }

    /// <summary>칸들을 클립보드에 넣을 글로 만든다. ParseClipboard로 다시 읽으면 같은 칸이 된다.</summary>
    public static string FormatClipboard(IEnumerable<IEnumerable<string>> rows)
    {
        var builder = new StringBuilder();
        foreach (var row in rows)
        {
            var first = true;
            foreach (var cell in row)
            {
                if (!first) builder.Append('\t');
                first = false;
                if (cell.IndexOfAny(['\t', '\n', '\r']) >= 0 || cell.StartsWith('"'))
                    builder.Append('"').Append(cell.Replace("\"", "\"\"")).Append('"');
                else
                    builder.Append(cell);
            }
            builder.Append("\r\n");
        }
        return builder.ToString();
    }

    /// <summary>"1,200", "-3.5", "25%", "₩1,000"처럼 숫자로 읽히는 글자인지. 백분율은 100으로 나눈 값을 준다.</summary>
    public static bool TryParseNumber(string text, out double value)
    {
        value = 0;
        var span = text.AsSpan().Trim();
        if (span.IsEmpty) return false;
        // 글자로 시작하는 것(NaN, Infinity 같은 낱말)은 숫자로 보지 않는다.
        if (char.IsLetter(span[0])) return false;
        var percent = span[^1] == '%';
        if (percent) span = span[..^1];
        if (!double.TryParse(span, NumberStyles.Any, CultureInfo.CurrentCulture, out value) || !double.IsFinite(value)) return false;
        if (percent) value /= 100;
        return true;
    }
}
