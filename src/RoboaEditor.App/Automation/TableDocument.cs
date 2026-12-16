using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using RoboaEditor.Core;

namespace RoboaEditor.App.Automation;

/// <summary>
/// 표(CSV, 엑셀)를 AI가 읽고 고치는 규칙. 칸은 엑셀처럼 B3, 범위는 A1:C10으로 가리키고, 고치기는 적힌 순서대로 적용해
/// 실행 취소 한 번으로 묶는다. 화면과 같은 TableEditor를 거치므로 사람이 고친 것과 똑같이 되돌리고 저장한다.
/// </summary>
internal static partial class TableDocument
{
    private const int DefaultRows = 200;
    private const int MaxCells = 200_000;
    private const int MaxLines = 10_000;

    [GeneratedRegex(@"^\$?([A-Za-z]{1,3})\$?(\d{1,7})$")]
    private static partial Regex CellName();

    public static string Read(TableEditor table, TableSheetEditor? shown, string title, JsonElement args)
    {
        var sheet = Sheet(table, shown, args, "read_document");
        var head = new StringBuilder(title);
        if (table.Sheets.Count > 1)
            head.Append(" · 시트 ").Append(string.Join(", ", table.Sheets.Select(s => $"{s.Index + 1} \"{s.Name}\"{(s == sheet ? "(읽는 시트)" : "")}")));
        head.Append($" · {sheet.Rows.Count}행 × {sheet.ColumnCount}열");

        var body = new StringBuilder();
        if (DocumentTools.Text(args, "find") is { Length: > 0 } find)
        {
            var hits = 0;
            for (var r = 0; r < sheet.Rows.Count && hits < DefaultRows; r++)
            for (var c = 0; c < sheet.ColumnCount && hits < DefaultRows; c++)
            {
                var row = sheet.Rows[r];
                if (!row.Cells[c].Contains(find, StringComparison.Ordinal) && !row[c].Contains(find, StringComparison.Ordinal)) continue;
                body.Append(TableEditor.ColumnName(c)).Append(r + 1).Append('\t').Append(Cell(row, c)).Append('\n');
                hits++;
            }
            head.Append($" · \"{find}\" 글이 든 칸 {hits}개{(hits == DefaultRows ? "(더 있을 수 있어요)" : "")}");
            return $"{head}\n{body}".TrimEnd('\n');
        }

        int top = 0, left = 0, bottom = Math.Min(sheet.Rows.Count, DefaultRows) - 1, right = sheet.ColumnCount - 1;
        if (DocumentTools.Text(args, "range") is { Length: > 0 } range)
        {
            (top, left, bottom, right) = Range(range, "read_document");
            bottom = Math.Min(bottom, sheet.Rows.Count - 1);
            right = Math.Min(right, sheet.ColumnCount - 1);
        }
        int? next = null;
        var last = top - 1;
        for (var r = top; r <= bottom; r++)
        {
            if (body.Length > DocumentTools.MaxChars)
            {
                next = r + 1;
                break;
            }
            last = r;
            var row = sheet.Rows[r];
            var end = right;
            while (end >= left && row.Cells[end].Length == 0) end--;
            // 빈 행은 줄 번호가 건너뛰는 것으로 알 수 있으므로 적지 않는다.
            if (end < left) continue;
            body.Append(r + 1);
            for (var c = left; c <= end; c++) body.Append('\t').Append(Cell(row, c));
            body.Append('\n');
        }
        if (next is null && bottom < sheet.Rows.Count - 1 && !args.TryGetProperty("range", out _)) next = bottom + 2;
        if (last >= top && right >= left)
            head.Append($" · {TableEditor.ColumnName(left)}{top + 1}:{TableEditor.ColumnName(right)}{last + 1}");
        if (next is not null) head.Append($" · 이어서 읽으려면 range={TableEditor.ColumnName(left)}{next}:{TableEditor.ColumnName(right)}{Math.Min(sheet.Rows.Count, next.Value + DefaultRows - 1)}");
        var columns = new StringBuilder();
        for (var c = left; c <= right; c++) columns.Append('\t').Append(TableEditor.ColumnName(c));
        return $"{head}\n{columns}\n{body}".TrimEnd('\n');
    }

    // 수식은 결과도 함께 보여 준다. 그 밖에는 칸에 든 그대로의 글자가 고칠 때 넣을 값이다.
    private static string Cell(TableRow row, int column)
    {
        var raw = row.Cells[column];
        var shown = row[column];
        var text = raw.StartsWith('=') && shown != raw ? $"{raw} ⇒ {shown}" : raw;
        return text.Replace("\r", "").Replace("\n", "\\n").Replace("\t", "\\t");
    }

    /// <summary>고치기를 순서대로 적용한다. 돌려주는 시트는 마지막으로 고친 시트로, 화면이 그 시트를 보여 준다.</summary>
    public static (IReadOnlyList<string> Notes, TableSheetEditor? Touched) Edit(TableEditor table, TableSheetEditor? shown, JsonElement edits)
    {
        // 먼저 모두 읽어서 틀린 것이 있으면 아무것도 고치지 않는다.
        // 앞의 고치기가 넣은 시트를 뒤의 고치기가 쓸 수 있도록, 시트는 차례가 왔을 때 찾는다.
        TableSheetEditor? touched = null;
        var steps = new List<(Func<TableSheetEditor> Sheet, Func<TableSheetEditor, string> Run)>();
        var order = 0;
        foreach (var edit in DocumentTools.Edits(edits))
        {
            order++;
            var op = DocumentTools.Text(edit, "op") ?? "";
            var where = $"{order}번째 고치기({op})";
            var sheet = () => Sheet(table, shown, edit, where);
            if (!table.Formatted && NeedsFormat.Contains(op)) throw new EditException($"{where}: 이 파일(CSV)에는 서식·병합·시트를 담을 수 없어요. 엑셀 파일에서만 돼요");
            int Count() => DocumentTools.Number(edit, "count") is { } n ? n is >= 1 and <= MaxLines ? n : throw new EditException($"{where}: count는 1~{MaxLines}이어야 해요") : 1;
            switch (op)
            {
                case "set_cells":
                {
                    var (top, left, _, _) = Range(DocumentTools.Text(edit, "cell") ?? throw new EditException($"{where}: cell 값이 필요해요(예: B2)"), where);
                    var values = Values(edit, where);
                    steps.Add((sheet, s =>
                    {
                        for (var r = 0; r < values.Count; r++)
                        for (var c = 0; c < values[r].Count; c++)
                            s.SetCell(top + r, left + c, values[r][c]);
                        var width = values.Max(v => v.Count);
                        return values.Count == 1 && width == 1
                            ? $"{TableEditor.ColumnName(left)}{top + 1} 칸에 값을 넣었어요"
                            : $"{TableEditor.ColumnName(left)}{top + 1}부터 {values.Count}행 × {width}열에 값을 넣었어요";
                    }));
                    break;
                }
                case "replace":
                {
                    var find = DocumentTools.Text(edit, "find") is { Length: > 0 } f ? f : throw new EditException($"{where}: find 값이 필요해요");
                    var with = DocumentTools.Text(edit, "with") ?? throw new EditException($"{where}: with 값이 필요해요");
                    var all = DocumentTools.Flag(edit, "all");
                    steps.Add((sheet, s =>
                    {
                        var hits = new List<(int Row, int Column)>();
                        for (var r = 0; r < s.Rows.Count; r++)
                        for (var c = 0; c < s.ColumnCount; c++)
                            if (s.Rows[r].Cells[c].Contains(find, StringComparison.Ordinal)) hits.Add((r, c));
                        if (hits.Count == 0) throw new EditException($"{where}: \"{find}\" 글이 든 칸을 찾지 못했어요");
                        if (hits.Count > 1 && !all)
                            throw new EditException($"{where}: \"{find}\" 글이 든 칸이 {hits.Count}개예요. 모두 바꾸려면 all을 true로 하거나 set_cells로 칸을 정해 주세요");
                        foreach (var (r, c) in hits) s.SetCell(r, c, s.Rows[r].Cells[c].Replace(find, with, StringComparison.Ordinal));
                        return $"\"{find}\" 글이 든 칸 {hits.Count}개를 바꿨어요";
                    }));
                    break;
                }
                case "insert_rows" or "delete_rows":
                {
                    var row = DocumentTools.Number(edit, "row") is { } n and >= 1 ? n - 1 : throw new EditException($"{where}: row 값(1부터)이 필요해요");
                    var count = Count();
                    steps.Add((sheet, s =>
                    {
                        if (op == "insert_rows")
                        {
                            s.InsertRows(Math.Min(row, s.Rows.Count), count);
                            return $"{row + 1}행 자리에 {count}행을 넣었어요";
                        }
                        if (row >= s.Rows.Count) throw new EditException($"{where}: {row + 1}행이 없어요(1~{s.Rows.Count})");
                        s.DeleteRows(Enumerable.Range(row, count));
                        return $"{row + 1}행부터 {count}행을 지웠어요";
                    }));
                    break;
                }
                case "insert_columns" or "delete_columns":
                {
                    var column = Column(edit, where);
                    var count = Count();
                    steps.Add((sheet, s =>
                    {
                        if (op == "insert_columns")
                        {
                            s.InsertColumns(Math.Min(column, s.ColumnCount), count);
                            return $"{TableEditor.ColumnName(column)}열 자리에 {count}열을 넣었어요";
                        }
                        if (column >= s.ColumnCount) throw new EditException($"{where}: {TableEditor.ColumnName(column)}열이 없어요");
                        s.DeleteColumns(Enumerable.Range(column, count));
                        return $"{TableEditor.ColumnName(column)}열부터 {count}열을 지웠어요";
                    }));
                    break;
                }
                case "format":
                {
                    var range = Block(edit, where);
                    var change = Style(edit, where);
                    var border = DocumentTools.Text(edit, "border") is { } place ? Place(place, where) : (BorderPlace?)null;
                    if (change == new CellStyleChange() && border is null) throw new EditException($"{where}: 바꿀 서식(bold, fill, border 등)을 하나 이상 적어 주세요");
                    steps.Add((sheet, s =>
                    {
                        Grow(s, range);
                        s.SetStyle(range, change);
                        if (border is { } at) s.SetBorder(range, at, new CellEdge(CellLine.Thin));
                        return $"{Name(range)}의 서식을 바꿨어요";
                    }));
                    break;
                }
                case "merge" or "unmerge":
                {
                    var range = Block(edit, where);
                    steps.Add((sheet, s =>
                    {
                        Grow(s, range);
                        if (op == "merge") s.Merge(range);
                        else s.Unmerge(range);
                        return op == "merge" ? $"{Name(range)}를 합쳤어요" : $"{Name(range)}의 병합을 풀었어요";
                    }));
                    break;
                }
                case "sort":
                {
                    var range = Block(edit, where);
                    var by = Column(edit, where);
                    if (by < range.Left || by > range.Right) throw new EditException($"{where}: column은 정렬할 범위 안의 열이어야 해요");
                    steps.Add((sheet, s => s.Sort(range, by, DocumentTools.Flag(edit, "descending"))
                        ? $"{Name(range)}를 {TableEditor.ColumnName(by)}열로 정렬했어요"
                        : throw new EditException($"{where}: 합친 칸이 걸쳐 있어서 정렬할 수 없어요. unmerge를 먼저 해 주세요")));
                    break;
                }
                case "column_width":
                {
                    var column = Column(edit, where);
                    var width = DocumentTools.Number(edit, "width") is { } w and >= 10 and <= 1000 ? w : throw new EditException($"{where}: width(픽셀, 10~1000)가 필요해요");
                    steps.Add((sheet, s =>
                    {
                        if (column >= s.ColumnCount) throw new EditException($"{where}: {TableEditor.ColumnName(column)}열이 없어요");
                        s.SetColumnWidth(column, width);
                        return $"{TableEditor.ColumnName(column)}열 너비를 {width}픽셀로 정했어요";
                    }));
                    break;
                }
                case "add_sheet" or "rename_sheet":
                {
                    var name = DocumentTools.Text(edit, "name") ?? throw new EditException($"{where}: name 값이 필요해요");
                    steps.Add((op == "add_sheet" ? () => table.Sheets[^1] : sheet, s =>
                    {
                        if (table.SheetNameProblem(name, op == "add_sheet" ? null : s) is { } problem) throw new EditException($"{where}: {problem}");
                        if (op == "add_sheet") touched = table.AddSheet(table.Sheets.Count, name);
                        else table.RenameSheet(s, name);
                        return op == "add_sheet" ? $"\"{name}\" 시트를 넣었어요" : $"시트 이름을 \"{name}\"로 바꿨어요";
                    }));
                    break;
                }
                case "delete_sheet":
                    steps.Add((sheet, s => table.DeleteSheet(s) ? $"\"{s.Name}\" 시트를 지웠어요" : throw new EditException($"{where}: 마지막 시트는 지울 수 없어요")));
                    break;
                default:
                    throw new EditException($"{where}: 표에서 쓸 수 있는 op는 set_cells, replace, insert_rows, delete_rows, insert_columns, delete_columns, {string.Join(", ", NeedsFormat)}예요");
            }
        }

        var notes = new List<string>();
        table.Batch(() =>
        {
            foreach (var (find, run) in steps)
            {
                var sheet = find();
                touched = sheet;
                notes.Add(run(sheet));
            }
        });
        return (notes, touched is { Index: >= 0 } ? touched : null);
    }

    // 엑셀처럼 서식과 시트를 담는 파일에서만 되는 고치기.
    private static readonly string[] NeedsFormat = ["format", "merge", "unmerge", "sort", "column_width", "add_sheet", "rename_sheet", "delete_sheet"];

    private static CellRange Block(JsonElement edit, string where)
    {
        var (top, left, bottom, right) = Range(DocumentTools.Text(edit, "range") ?? throw new EditException($"{where}: range 값이 필요해요(예: A1:C10)"), where);
        if ((long)(bottom - top + 1) * (right - left + 1) > MaxCells) throw new EditException($"{where}: 한 번에 {MaxCells}칸까지만 고칠 수 있어요");
        return new(top, left, bottom - top + 1, right - left + 1);
    }

    private static string Name(CellRange range) => $"{TableEditor.ColumnName(range.Left)}{range.Top + 1}:{TableEditor.ColumnName(range.Right)}{range.Bottom + 1}";

    // 표 밖까지 서식을 주면 거기까지 빈칸을 늘린다.
    private static void Grow(TableSheetEditor sheet, CellRange range)
    {
        if (range.Bottom >= sheet.Rows.Count) sheet.InsertRows(sheet.Rows.Count, range.Bottom - sheet.Rows.Count + 1);
        if (range.Right >= sheet.ColumnCount) sheet.InsertColumns(sheet.ColumnCount, range.Right - sheet.ColumnCount + 1);
    }

    private static CellStyleChange Style(JsonElement edit, string where)
    {
        bool? Flag(string name) => edit.TryGetProperty(name, out var value) ? value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new EditException($"{where}: {name}은(는) true나 false여야 해요"),
        } : null;
        string? Color(string name) => DocumentTools.Text(edit, name) switch
        {
            null => null,
            "" or "none" or "auto" => "",
            var text => ColorPalette.Normalize(text) ?? throw new EditException($"{where}: {name}은(는) #RRGGBB로 적어 주세요(지우려면 none)"),
        };
        T? One<T>(string name, params (string Word, T Value)[] words) where T : struct => DocumentTools.Text(edit, name) is not { } text ? null
            : words.FirstOrDefault(w => w.Word == text) is { Word: not null } found ? found.Value
            : throw new EditException($"{where}: {name}은(는) {string.Join(", ", words.Select(w => w.Word))} 가운데 하나여야 해요");
        double? size = null;
        if (edit.TryGetProperty("size", out var number)) size = number.ValueKind == JsonValueKind.Number && number.GetDouble() is >= 1 and <= 400 and var s ? s : throw new EditException($"{where}: size는 1~400(pt)이어야 해요");
        return new()
        {
            Clear = DocumentTools.Flag(edit, "clear"),
            Font = DocumentTools.Text(edit, "font"),
            Size = size,
            Bold = Flag("bold"),
            Italic = Flag("italic"),
            Underline = Flag("underline"),
            Strike = Flag("strike"),
            Color = Color("color"),
            Fill = Color("fill"),
            Wrap = Flag("wrap"),
            Align = One("align", ("left", CellAlign.Left), ("center", CellAlign.Center), ("right", CellAlign.Right), ("general", CellAlign.General)),
            Vertical = One("vertical", ("top", CellVertical.Top), ("center", CellVertical.Center), ("bottom", CellVertical.Bottom)),
            NumberFormat = DocumentTools.Text(edit, "number_format"),
        };
    }

    private static BorderPlace Place(string text, string where) => text switch
    {
        "all" => BorderPlace.All,
        "outside" => BorderPlace.Outside,
        "top" => BorderPlace.Top,
        "bottom" => BorderPlace.Bottom,
        "left" => BorderPlace.Left,
        "right" => BorderPlace.Right,
        "none" => BorderPlace.None,
        _ => throw new EditException($"{where}: border는 all, outside, top, bottom, left, right, none 가운데 하나여야 해요"),
    };

    private static TableSheetEditor Sheet(TableEditor table, TableSheetEditor? shown, JsonElement args, string where)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty("sheet", out var value)) return shown ?? table.Sheets[0];
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number))
            return number >= 1 && number <= table.Sheets.Count ? table.Sheets[number - 1] : throw new EditException($"{where}: {number}번 시트가 없어요(1~{table.Sheets.Count})");
        var name = value.GetString() ?? "";
        return table.Sheets.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase))
               ?? (int.TryParse(name, out var index) && index >= 1 && index <= table.Sheets.Count ? table.Sheets[index - 1] : null)
               ?? throw new EditException($"{where}: \"{name}\" 시트가 없어요. 있는 시트: {string.Join(", ", table.Sheets.Select(s => s.Name))}");
    }

    private static (int Top, int Left, int Bottom, int Right) Range(string text, string where)
    {
        var parts = text.Trim().Split(':');
        if (parts.Length is 1 or 2 && CellName().Match(parts[0]) is { Success: true } first)
        {
            var (top, left) = (int.Parse(first.Groups[2].Value) - 1, ColumnIndex(first.Groups[1].Value));
            if (parts.Length == 1 && top >= 0) return (top, left, top, left);
            if (parts.Length == 2 && CellName().Match(parts[1]) is { Success: true } second && top >= 0)
            {
                var (bottom, right) = (int.Parse(second.Groups[2].Value) - 1, ColumnIndex(second.Groups[1].Value));
                return (Math.Min(top, bottom), Math.Min(left, right), Math.Max(top, bottom), Math.Max(left, right));
            }
        }
        throw new EditException($"{where}: \"{text}\" 범위를 읽지 못했어요. B2나 A1:C10처럼 적어 주세요");
    }

    private static int ColumnIndex(string letters)
    {
        var index = 0;
        foreach (var letter in letters.ToUpperInvariant()) index = index * 26 + (letter - 'A' + 1);
        return index - 1;
    }

    private static int Column(JsonElement edit, string where)
    {
        if (!edit.TryGetProperty("column", out var value)) throw new EditException($"{where}: column 값이 필요해요(예: C)");
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) && number >= 1) return number - 1;
        var text = value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim() : "";
        return text.Length is >= 1 and <= 3 && text.All(char.IsAsciiLetter) ? ColumnIndex(text) : throw new EditException($"{where}: \"{text}\" 열을 읽지 못했어요. C처럼 적어 주세요");
    }

    private static List<List<string>> Values(JsonElement edit, string where)
    {
        var rows = new List<List<string>>();
        if (edit.TryGetProperty("values", out var values) && values.ValueKind == JsonValueKind.Array)
        {
            foreach (var row in values.EnumerateArray())
                rows.Add(row.ValueKind == JsonValueKind.Array ? row.EnumerateArray().Select(Scalar).ToList() : [Scalar(row)]);
        }
        else if (edit.TryGetProperty("value", out var value)) rows.Add([Scalar(value)]);
        if (rows.Count == 0 || rows.All(r => r.Count == 0)) throw new EditException($"{where}: values(행들의 배열)나 value 값이 필요해요");
        if (rows.Sum(r => (long)r.Count) > MaxCells) throw new EditException($"{where}: 한 번에 {MaxCells}칸까지만 넣을 수 있어요");
        return rows;
    }

    private static string Scalar(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString()!,
        JsonValueKind.Number => value.TryGetDecimal(out var number) ? number.ToString(CultureInfo.InvariantCulture) : value.GetRawText(),
        JsonValueKind.True => "TRUE",
        JsonValueKind.False => "FALSE",
        JsonValueKind.Null or JsonValueKind.Undefined => "",
        _ => value.GetRawText(),
    };
}
