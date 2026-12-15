using System.IO;
using System.Text;
using MediaPlayer.Core;

namespace MediaPlayer.Plugin.Csv;

/// <summary>
/// CSV·TSV를 읽고 쓴다. 읽을 때 본 인코딩(BOM 유무 포함), 구분자, 줄바꿈 방식을 기억해 두었다가
/// 저장할 때 그대로 써서, 고친 칸 말고는 원래 파일과 같은 모양으로 남긴다.
/// </summary>
public sealed class CsvFormat : ITableFormat
{
    private static readonly char[] Candidates = [',', '\t', ';', '|'];

    static CsvFormat() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public string Name => "CSV 표";

    public IReadOnlyCollection<string> Extensions { get; } = [".csv", ".tsv"];

    private sealed record CsvLayout(Encoding Encoding, char Delimiter, string NewLine, bool TrailingNewLine);

    public TableFile Read(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var (encoding, text) = Decode(bytes);
        var delimiter = Path.GetExtension(path).Equals(".tsv", StringComparison.OrdinalIgnoreCase) ? '\t' : GuessDelimiter(text);
        var newLine = text.Contains("\r\n", StringComparison.Ordinal) || !text.Contains('\n') ? "\r\n" : "\n";
        var layout = new CsvLayout(encoding, delimiter, newLine, text.EndsWith('\n') || text.EndsWith('\r') || text.Length == 0);
        return new TableFile
        {
            Sheets = [new TableSheet { Name = Path.GetFileNameWithoutExtension(path), Rows = Parse(text, delimiter) }],
            Format = layout,
            Description = Describe(layout),
        };
    }

    public void Write(TableFile table, string path)
    {
        var layout = table.Format as CsvLayout ?? new CsvLayout(new UTF8Encoding(true), ',', "\r\n", true);
        var rows = table.Sheets.FirstOrDefault()?.Rows ?? [];
        var builder = new StringBuilder();
        for (var r = 0; r < rows.Count; r++)
        {
            if (r > 0) builder.Append(layout.NewLine);
            var row = rows[r];
            for (var c = 0; c < row.Count; c++)
            {
                if (c > 0) builder.Append(layout.Delimiter);
                AppendField(builder, row[c], layout.Delimiter);
            }
        }
        if (layout.TrailingNewLine && rows.Count > 0) builder.Append(layout.NewLine);

        // 쓰다가 실패해도 원본이 깨지지 않도록 옆에 먼저 쓰고 바꿔 끼운다.
        var temp = path + ".saving";
        try
        {
            using (var stream = File.Create(temp))
            {
                stream.Write(layout.Encoding.GetPreamble());
                stream.Write(layout.Encoding.GetBytes(builder.ToString()));
            }
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    /// <summary>BOM을 먼저 보고, 없으면 UTF-8로 읽어 보다가 깨지면 한글 Windows의 기본 인코딩(CP949)으로 읽는다.</summary>
    private static (Encoding, string) Decode(byte[] bytes)
    {
        if (bytes is [0xEF, 0xBB, 0xBF, ..])
            return (new UTF8Encoding(true), Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3));
        if (bytes is [0xFF, 0xFE, ..])
            return (new UnicodeEncoding(false, true), Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2));
        if (bytes is [0xFE, 0xFF, ..])
            return (new UnicodeEncoding(true, true), Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2));
        try
        {
            var strict = new UTF8Encoding(false, throwOnInvalidBytes: true);
            return (new UTF8Encoding(false), strict.GetString(bytes));
        }
        catch (DecoderFallbackException)
        {
            var cp949 = Encoding.GetEncoding(949);
            return (cp949, cp949.GetString(bytes));
        }
    }

    /// <summary>첫 줄(따옴표 밖)에 가장 많이 나온 구분자를 고른다. 아무것도 없으면 쉼표.</summary>
    private static char GuessDelimiter(string text)
    {
        var counts = new int[Candidates.Length];
        var quoted = false;
        foreach (var c in text)
        {
            if (c == '"') quoted = !quoted;
            else if (!quoted && c is '\n' or '\r') break;
            else if (!quoted && Array.IndexOf(Candidates, c) is var i and >= 0) counts[i]++;
        }
        var best = 0;
        for (var i = 1; i < counts.Length; i++)
            if (counts[i] > counts[best]) best = i;
        return Candidates[best];
    }

    /// <summary>RFC 4180 방식: 따옴표로 감싼 칸 안의 구분자·줄바꿈은 글자로 보고, ""는 따옴표 하나다.</summary>
    private static List<List<string>> Parse(string text, char delimiter)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        var rowHasContent = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c != '"') field.Append(c);
                else if (i + 1 < text.Length && text[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                }
                else quoted = false;
                continue;
            }
            if (c == '"')
            {
                quoted = true;
                rowHasContent = true;
            }
            else if (c == delimiter)
            {
                row.Add(field.ToString());
                field.Clear();
                rowHasContent = true;
            }
            else if (c is '\r' or '\n')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(field.ToString());
                field.Clear();
                rows.Add(row);
                row = [];
                rowHasContent = false;
            }
            else
            {
                field.Append(c);
                rowHasContent = true;
            }
        }
        if (rowHasContent || field.Length > 0)
        {
            row.Add(field.ToString());
            rows.Add(row);
        }
        return rows;
    }

    private static void AppendField(StringBuilder builder, string value, char delimiter)
    {
        if (value.IndexOfAny([delimiter, '"', '\r', '\n']) < 0)
        {
            builder.Append(value);
            return;
        }
        builder.Append('"').Append(value.Replace("\"", "\"\"")).Append('"');
    }

    private static string Describe(CsvLayout layout)
    {
        var encoding = layout.Encoding switch
        {
            UTF8Encoding utf8 => utf8.GetPreamble().Length > 0 ? "UTF-8 (BOM)" : "UTF-8",
            UnicodeEncoding => "UTF-16",
            { CodePage: 949 } => "한글 ANSI(CP949)",
            var other => other.WebName,
        };
        var delimiter = layout.Delimiter switch { ',' => "쉼표", '\t' => "탭", ';' => "세미콜론", _ => "세로선" };
        return $"{encoding} · {delimiter}";
    }
}
