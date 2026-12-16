using System.Text;
using System.Text.Json;

namespace RoboaEditor.App.Automation;

/// <summary>AI가 시킨 고치기를 할 수 없을 때. 글은 AI에게 그대로 돌려준다.</summary>
internal sealed class EditException(string message) : Exception(message);

/// <summary>
/// 글자로만 된 문서(텍스트, 마크다운)를 AI가 읽고 고치는 규칙. 줄 하나를 문단 하나로 보고 L1, L2…로 가리킨다.
/// 고치기는 모두 고치기 전 원문 위의 치환 목록으로 풀어서, 입력 상자가 실행 취소 한 번으로 되돌릴 수 있게 한다.
/// </summary>
internal static class TextEdits
{
    /// <summary>원문의 Start부터 Length 글자를 Text로 바꾼다.</summary>
    public sealed record Change(int Start, int Length, string Text);

    /// <summary>Changes는 앞에서부터 차례로 놓여 있고 서로 겹치지 않는다.</summary>
    public sealed record Plan(IReadOnlyList<Change> Changes, IReadOnlyList<string> Notes);

    // End는 줄 끝(줄 바꿈 글자 앞), Next는 다음 줄이 시작하는 자리.
    private readonly record struct Line(int Start, int End, int Next);

    private static List<Line> Lines(string text)
    {
        var lines = new List<Line>();
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] is not ('\n' or '\r')) continue;
            var next = text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n' ? i + 2 : i + 1;
            lines.Add(new Line(start, i, next));
            start = next;
            i = next - 1;
        }
        // 줄 바꿈으로 끝난 글의 마지막 빈 줄은 줄로 세지 않는다.
        if (start < text.Length) lines.Add(new Line(start, text.Length, text.Length));
        return lines;
    }

    private static string NewLine(string text)
    {
        var index = text.IndexOf('\n');
        return index < 0 ? Environment.NewLine : index > 0 && text[index - 1] == '\r' ? "\r\n" : "\n";
    }

    public static string Read(string text, string title, JsonElement args)
    {
        var lines = Lines(text);
        var find = DocumentTools.Text(args, "find");
        var from = Math.Max(1, DocumentTools.Number(args, "from") ?? 1);
        var count = Math.Max(1, DocumentTools.Number(args, "count") ?? DocumentTools.DefaultCount);
        var body = new StringBuilder();
        int shown = 0, last = from - 1;
        int? next = null;
        for (var i = from - 1; i < lines.Count; i++)
        {
            var line = text[lines[i].Start..lines[i].End];
            if (find is not null && !line.Contains(find, StringComparison.Ordinal)) continue;
            if (shown == count || body.Length > DocumentTools.MaxChars)
            {
                next = i + 1;
                break;
            }
            body.Append('L').Append(i + 1).Append('\t').Append(line).Append('\n');
            shown++;
            last = i + 1;
        }
        var head = new StringBuilder($"{title} · {lines.Count}줄");
        if (find is not null) head.Append($" · \"{find}\" 글이 든 줄 {shown}개");
        else if (shown > 0) head.Append($" · L{from}~L{last}");
        if (next is not null) head.Append($" · 이어서 읽으려면 from={next}");
        return $"{head}\n{body}".TrimEnd('\n');
    }

    public static Plan Build(string text, JsonElement edits)
    {
        var lines = Lines(text);
        var newLine = NewLine(text);
        var changes = new List<(Change Change, int Order)>();
        var notes = new List<string>();
        var order = 0;
        foreach (var edit in DocumentTools.Edits(edits))
        {
            order++;
            var op = DocumentTools.Text(edit, "op") ?? "";
            var where = $"{order}번째 고치기({op})";
            Line? target = DocumentTools.Text(edit, "ref") is { } reference ? Resolve(lines, reference, where) : null;
            string Given(string name) => Normalize(DocumentTools.Text(edit, name) ?? throw new EditException($"{where}: {name} 값이 필요해요"), newLine);
            switch (op)
            {
                case "replace":
                {
                    var find = Given("find");
                    var with = Given("with");
                    if (find.Length == 0) throw new EditException($"{where}: find가 비어 있어요");
                    var (start, end) = target is { } line ? (line.Start, line.End) : (0, text.Length);
                    var found = new List<int>();
                    for (var at = start; (at = text.IndexOf(find, at, end - at, StringComparison.Ordinal)) >= 0; at += find.Length)
                        found.Add(at);
                    if (found.Count == 0) throw new EditException($"{where}: \"{find}\" 글을 찾지 못했어요");
                    if (found.Count > 1 && !DocumentTools.Flag(edit, "all"))
                        throw new EditException($"{where}: \"{find}\" 글이 {found.Count}군데 있어요. 모두 바꾸려면 all을 true로, 하나만 바꾸려면 ref로 줄을 정하거나 find를 더 길게 적어 주세요");
                    foreach (var at in found) changes.Add((new Change(at, find.Length, with), order));
                    notes.Add($"\"{find}\" {found.Count}군데를 바꿨어요");
                    break;
                }
                case "set_text":
                {
                    var content = Given("text");
                    changes.Add((target is { } line ? new Change(line.Start, line.End - line.Start, content) : new Change(0, text.Length, content), order));
                    notes.Add(target is null ? "글 전체를 바꿨어요" : $"{DocumentTools.Text(edit, "ref")} 줄을 바꿨어요");
                    break;
                }
                case "insert":
                {
                    var content = Given("text");
                    var before = DocumentTools.Text(edit, "where") == "before";
                    Change change;
                    if (target is { } line) change = before ? new Change(line.Start, 0, content + newLine) : new Change(line.End, 0, newLine + content);
                    else if (before) change = new Change(0, 0, content + newLine);
                    // 글 끝에 붙인다. 줄 바꿈으로 끝난 글이면 그 뒤에 새 줄을 놓는다.
                    else if (text.Length == 0) change = new Change(0, 0, content);
                    else change = text[^1] is '\n' or '\r' ? new Change(text.Length, 0, content + newLine) : new Change(text.Length, 0, newLine + content);
                    changes.Add((change, order));
                    notes.Add("줄을 넣었어요");
                    break;
                }
                case "delete":
                {
                    if (target is not { } line) throw new EditException($"{where}: ref 값이 필요해요");
                    // 마지막 줄이 줄 바꿈 없이 끝나면 앞줄의 줄 바꿈을 함께 지운다.
                    var index = lines.IndexOf(line);
                    var change = line.Next > line.End || index == 0
                        ? new Change(line.Start, line.Next - line.Start, "")
                        : new Change(lines[index - 1].End, line.End - lines[index - 1].End, "");
                    changes.Add((change, order));
                    notes.Add($"{DocumentTools.Text(edit, "ref")} 줄을 지웠어요");
                    break;
                }
                case "format":
                    throw new EditException($"{where}: 텍스트·마크다운 문서에는 서식이 없어요. 마크다운은 문법(**굵게** 등)으로 글을 고쳐 주세요");
                default:
                    throw new EditException($"{where}: 텍스트 문서에서 쓸 수 있는 op는 replace, set_text, insert, delete예요");
            }
        }

        // 같은 자리에서는 끼워 넣기가 먼저, 그다음은 적힌 순서대로.
        var sorted = changes.OrderBy(c => c.Change.Start).ThenBy(c => c.Change.Length == 0 ? 0 : 1).ThenBy(c => c.Order).Select(c => c.Change).ToList();
        for (var i = 1; i < sorted.Count; i++)
            if (sorted[i - 1].Start + sorted[i - 1].Length > sorted[i].Start)
                throw new EditException($"L{LineAt(text, sorted[i].Start)} 줄에서 고치기끼리 같은 글자를 건드려요. 나눠서 보내 주세요");
        return new Plan(sorted, notes);
    }

    private static int LineAt(string text, int offset) => text.AsSpan(0, Math.Min(offset, text.Length)).Count('\n') + 1;

    public static string Apply(string text, Plan plan)
    {
        var result = new StringBuilder(text.Length);
        var at = 0;
        foreach (var change in plan.Changes)
        {
            result.Append(text, at, change.Start - at).Append(change.Text);
            at = change.Start + change.Length;
        }
        return result.Append(text, at, text.Length - at).ToString();
    }

    private static Line Resolve(List<Line> lines, string reference, string where)
    {
        var digits = reference.TrimStart('L', 'l', 'p', 'P');
        if (!int.TryParse(digits, out var number)) throw new EditException($"{where}: \"{reference}\" ref를 읽지 못했어요. L3처럼 적어 주세요");
        if (number < 1 || number > lines.Count) throw new EditException($"{where}: {reference} 줄이 없어요(L1~L{lines.Count})");
        return lines[number - 1];
    }

    private static string Normalize(string value, string newLine) =>
        value.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", newLine);
}
