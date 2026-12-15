using System.IO;
using ClosedXML.Excel;
using RoboaViewer.Core;

namespace RoboaViewer.Plugin.Excel;

/// <summary>
/// 열어 둔 통합 문서 하나. 앱이 넘기는 변경 목록을 따라 통합 문서를 고치고, 칸 글자와 화면 글자를 읽어 준다.
/// 변경 목록이 앞서 적용한 것에서 늘어나기만 했으면 늘어난 것만 적용하고, 고친 칸과 수식 칸만 다시 읽는다.
/// 실행 취소로 목록이 줄거나 갈라졌으면 원본을 다시 열어 처음부터 적용한다.
/// </summary>
internal sealed class WorkbookSession
{
    private const string FailedMark = "#계산 불가";

    /// <summary>시트 하나에서 마지막으로 읽은 글자. 행 목록은 바꾸지 않고, 칸이 바뀌면 그 행을 새 목록으로 갈아 끼운다.</summary>
    private sealed class View(List<List<string>> rows, List<List<string>> shown, int columns, HashSet<(int Row, int Column)> formulas)
    {
        public List<List<string>> Rows { get; } = rows;
        public List<List<string>> Shown { get; } = shown;
        public int Columns { get; } = columns;
        public HashSet<(int Row, int Column)> Formulas { get; } = formulas;
    }

    private readonly Lock _gate = new();
    private readonly byte[] _bytes;
    private readonly List<TableEdit> _applied = [];
    // 넣으면 순환 참조가 되는 것으로 드러나서 글자로 넣기로 한 변경. 통합 문서를 다시 열어도 그대로 따른다.
    private readonly HashSet<TableEdit> _refused = new(ReferenceEqualityComparer.Instance);
    // 다음에 읽을 때 다시 읽어야 할 칸. _rereadAll이면 전부 다시 읽는다.
    private readonly HashSet<(int Sheet, int Row, int Column)> _touched = [];
    private XLWorkbook _workbook;
    private List<IXLWorksheet> _worksheets;
    // 엑셀이 저장해 둔 값을 그대로 보여 줄 수식 칸(시트별, 칸 → 화면 글자). ClosedXML이 계산하지 못하는 수식이다.
    private List<Dictionary<(int Row, int Column), string>> _kept;
    private List<View>? _views;
    private IXLCell? _scratch;
    private bool _primed;
    private bool _rereadAll = true;
    private bool _failed;
    // 원본에 계산하지 못하는 수식이 없는지. 그런 수식이 있으면 ClosedXML은 그 뒤 차례의 수식도 계산하지 못한다.
    private bool _healthy = true;
    // 이번에 읽는 동안 계산이 한 번 실패했는지. 그 뒤로는 아직 계산되지 않은 수식을 다시 시키지 않는다.
    private bool _stuck;
    // 방금 넣은 변경 가운데 수식으로 쓸 수 없어서 글자로 넣은 칸의 주소.
    private string? _rejected;

    public WorkbookSession(byte[] bytes)
    {
        _bytes = bytes;
        Open();
    }

    public IReadOnlyList<IXLWorksheet> Worksheets => _worksheets;

    /// <summary>막 연 통합 문서를 시트마다 내용이 든 마지막 행·열까지 읽는다.</summary>
    public List<TableSheet> Read(Func<IXLWorksheet, string> name)
    {
        lock (_gate)
        {
            var shape = _worksheets.Select(w => (
                w.LastRowUsed(XLCellsUsedOptions.Contents)?.RowNumber() ?? 0,
                w.LastColumnUsed(XLCellsUsedOptions.Contents)?.ColumnNumber() ?? 0)).ToList();
            return Refresh(shape).Select((sheet, i) => new TableSheet { Name = name(_worksheets[i]), Rows = sheet.Rows, Shown = sheet.Shown }).ToList();
        }
    }

    public TableCalculation Calculate(TableFile table)
    {
        lock (_gate)
        {
            Sync(table.Edits);
            var shape = table.Sheets.Select(s => (s.Rows.Count, s.Rows.Max(r => (int?)r.Count) ?? 0)).ToList();
            var sheets = Refresh(shape);
            return new TableCalculation
            {
                Sheets = sheets,
                Notice = _rejected is { } cell ? $"{cell}의 수식은 계산할 수 없어서 글자로 넣었어요"
                    : _failed ? "계산하지 못하는 수식이 있어요"
                    : null,
            };
        }
    }

    public void Save(TableFile table, string path)
    {
        lock (_gate)
        {
            Sync(table.Edits);
            var saved = new MemoryStream();
            try
            {
                // 수식 결과를 파일에 함께 써야, 계산하지 않고 저장된 값만 보여 주는 미리보기에서도 값이 보인다.
                _workbook.SaveAs(saved, new SaveOptions { EvaluateFormulasBeforeSaving = true });
            }
            catch (Exception ex) when (ex is not (IOException or OutOfMemoryException))
            {
                // 순환 참조처럼 계산하지 못하는 수식이 있으면 수식만 쓴다. 엑셀이 열 때 다시 계산한다.
                saved = new MemoryStream();
                _workbook.SaveAs(saved);
            }
            saved.Position = 0;
            AtomicFile.Write(path, saved.CopyTo);
        }
    }

    [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(_workbook), nameof(_worksheets), nameof(_kept))]
    private void Open()
    {
        _workbook?.Dispose();
        _workbook = new XLWorkbook(new MemoryStream(_bytes, writable: false));
        _worksheets = _workbook.Worksheets.OrderBy(w => w.Position).ToList();
        _kept = _worksheets.Select(_ => new Dictionary<(int, int), string>()).ToList();
        _applied.Clear();
        _touched.Clear();
        _views = null;
        _scratch = null;
        _primed = false;
        _rereadAll = true;
        _failed = false;
        _healthy = true;
    }

    /// <summary>통합 문서를 edits까지 적용한 상태로 맞춘다.</summary>
    private void Sync(List<TableEdit> edits)
    {
        _rejected = null;
        var same = 0;
        while (same < _applied.Count && same < edits.Count && _applied[same].Equals(edits[same])) same++;
        // 실행 취소로 목록이 줄었으면 처음부터 다시 적용한다. 그때 다시 지나가는 변경은 이미 알린 것이므로 또 알리지 않는다.
        var firstNew = same;
        if (same < _applied.Count)
        {
            Open();
            (same, firstNew) = (0, int.MaxValue);
        }
        if (same == edits.Count) return;

        Prime();
        for (var i = same; i < edits.Count; i++)
        {
            var edit = edits[i];
            var result = Apply(edit);
            if (result == Applied.Cyclic)
            {
                // 순환 참조를 한 번 계산하려 들면 ClosedXML의 계산 상태가 어긋난다. 이 변경은 글자로 넣기로 하고 처음부터 다시 적용한다.
                _refused.Add(edit);
                Open();
                Prime();
                i = -1;
                continue;
            }
            _applied.Add(edit);
            if (i >= firstNew && (result == Applied.AsText || _refused.Contains(edit))) _rejected = Address(edit);
        }
    }

    private enum Applied { Done, AsText, Cyclic }

    private string? Address(TableEdit edit) => edit switch
    {
        SetCellEdit e => _worksheets[e.Sheet].Cell(e.Row + 1, e.Column + 1).Address.ToString(),
        CopyCellEdit e => _worksheets[e.Sheet].Cell(e.Row + 1, e.Column + 1).Address.ToString(),
        _ => null,
    };

    /// <summary>
    /// 처음 고치기 전에 모든 수식을 한 번 계산시킨다. ClosedXML은 파일에 저장된 값을 그대로 쓰는 수식을 계산 엔진에 올리지 않아서,
    /// 이렇게 해 두어야 칸을 고쳤을 때 그 칸을 참조하는 수식이 다시 계산할 것으로 표시된다.
    /// ClosedXML이 계산하지 못하는 수식(모르는 함수 등)은 엑셀이 저장해 둔 값을 따로 들고 있다가, 다시 계산할 일이 생기기 전까지 보여 준다.
    /// </summary>
    private void Prime()
    {
        if (_primed) return;
        _primed = true;
        _rereadAll = true;
        _stuck = false;
        var cells = new List<(int Sheet, IXLCell Cell, string? Stored)>();
        for (var s = 0; s < _worksheets.Count; s++)
            foreach (var cell in _worksheets[s].CellsUsed(XLCellsUsedOptions.Contents, c => c.HasFormula))
                cells.Add((s, cell, cell.NeedsRecalculation ? null : CellText.Shown(cell)));
        // 수식 하나의 값을 물으면 ClosedXML은 다시 계산할 수식을 한꺼번에 계산한다. 하나씩 무효로 하고 계산하면 수식 수의 제곱만큼
        // 걸리므로, 전부 무효로 한 다음에 계산시킨다.
        foreach (var (_, cell, _) in cells) cell.InvalidateFormula();
        foreach (var (s, cell, stored) in cells)
        {
            var key = (cell.Address.RowNumber - 1, cell.Address.ColumnNumber - 1);
            if (!Evaluate(cell))
            {
                if (stored is not null) _kept[s][key] = stored;
            }
            else if (cell.CachedValue.IsError && stored is not null && stored != CellText.Shown(cell))
                _kept[s][key] = stored;
        }
    }

    /// <summary>
    /// 수식 칸의 값을 계산해 둔다. 계산하지 못했으면 false. 하나가 실패하면 ClosedXML은 그 뒤 차례의 수식도 계산하지 못하고
    /// 다시 시켜도 같은 자리에서 멈추므로, 한 번 실패한 뒤에는 아직 계산되지 않은 칸을 다시 계산시키지 않는다.
    /// </summary>
    private bool Evaluate(IXLCell cell)
    {
        if (!cell.NeedsRecalculation) return true;
        if (_stuck) return false;
        try
        {
            _ = cell.Value;
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            (_stuck, _healthy) = (true, false);
            return false;
        }
    }

    private Applied Apply(TableEdit edit)
    {
        var worksheet = _worksheets[edit.Sheet];
        switch (edit)
        {
            case SetCellEdit e:
            {
                var cell = worksheet.Cell(e.Row + 1, e.Column + 1);
                Touch(e.Sheet, e.Row, e.Column);
                if (_refused.Contains(e))
                {
                    CellText.SetText(cell, e.Text);
                    return Applied.Done;
                }
                if (!CellText.Set(cell, e.Text, IsValidFormula)) return Applied.AsText;
                return Calculates(cell) ? Applied.Done : Applied.Cyclic;
            }
            case CopyCellEdit e:
            {
                var cell = worksheet.Cell(e.Row + 1, e.Column + 1);
                Touch(e.Sheet, e.Row, e.Column);
                CellText.Copy(_worksheets[e.SourceSheet].Cell(e.SourceRow + 1, e.SourceColumn + 1), cell);
                if (_refused.Contains(e))
                {
                    CellText.SetText(cell, "=" + cell.FormulaA1);
                    return Applied.Done;
                }
                return Calculates(cell) ? Applied.Done : Applied.Cyclic;
            }
            case InsertRowsEdit e:
                worksheet.Row(e.Index + 1).InsertRowsAbove(e.Count);
                break;
            case DeleteRowsEdit e:
                foreach (var (first, count) in Runs(e.Indices))
                {
                    DeletedReferences.Fix(_worksheets, worksheet, rows: true, first + 1, first + count);
                    worksheet.Rows(first + 1, first + count).Delete();
                }
                break;
            case InsertColumnsEdit e:
                worksheet.Column(e.Index + 1).InsertColumnsBefore(e.Count);
                break;
            case DeleteColumnsEdit e:
                foreach (var (first, count) in Runs(e.Indices))
                {
                    DeletedReferences.Fix(_worksheets, worksheet, rows: false, first + 1, first + count);
                    worksheet.Columns(first + 1, first + count).Delete();
                }
                break;
        }
        // 행·열이 밀리면 다른 시트의 수식 글자도 바뀌므로 전부 다시 읽는다. 들고 있던 저장 값은 자리가 어긋나므로 버린다.
        _kept[edit.Sheet].Clear();
        _rereadAll = true;
        return Applied.Done;
    }

    /// <summary>
    /// 방금 넣은 수식이 계산되는지. 순환 참조처럼 넣고 나서야 알 수 있는 것을 여기서 걸러서, 통합 문서에 계산하지 못하는 수식이
    /// 남지 않게 한다. 원본에 이미 그런 수식이 있으면 무엇 때문에 실패했는지 가릴 수 없으므로 그대로 둔다.
    /// </summary>
    private bool Calculates(IXLCell cell)
    {
        if (!cell.HasFormula || !_healthy) return true;
        try
        {
            _ = cell.Value;
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return false;
        }
    }

    private void Touch(int sheet, int row, int column)
    {
        _kept[sheet].Remove((row, column));
        _touched.Add((sheet, row, column));
    }

    private bool IsValidFormula(string formula)
    {
        _scratch ??= new XLWorkbook().AddWorksheet("s").Cell(1, 1);
        var valid = CellText.IsValidFormula(_scratch, formula, out var reusable);
        // 계산이 예외로 끝난 통합 문서는 ClosedXML 안의 상태가 어긋나 있어서 다시 쓰지 않는다.
        if (!reusable) _scratch = null;
        return valid;
    }

    /// <summary>오름차순 번호를 이어진 묶음으로 나눠, 지워도 앞 번호가 밀리지 않도록 뒤 묶음부터 돌려준다.</summary>
    private static List<(int First, int Count)> Runs(IReadOnlyList<int> indices)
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

    /// <summary>
    /// 시트마다 A1부터 shape의 행 × 열을 읽어 돌려준다. 마지막으로 읽은 뒤로 칸만 고쳤고 모양이 같으면,
    /// 고친 칸과 수식 칸만 새로 읽는다. 돌려준 목록은 다음에 읽을 때도 바꾸지 않는다.
    /// </summary>
    private List<TableSheet> Refresh(List<(int Rows, int Columns)> shape)
    {
        (_failed, _stuck) = (false, false);
        var views = _views;
        var changedOnly = !_rereadAll && views is not null && views.Count == shape.Count &&
                          views.Select((v, i) => v.Rows.Count == shape[i].Rows && v.Columns == shape[i].Columns).All(same => same);
        views = changedOnly
            ? views!.Select((v, i) => ReadChanged(i, v)).ToList()
            : _worksheets.Select((_, i) => ReadWhole(i, shape[i].Rows, shape[i].Columns)).ToList();
        _views = views;
        _touched.Clear();
        _rereadAll = false;
        return views.Select(v => new TableSheet { Rows = [.. v.Rows], Shown = [.. v.Shown] }).ToList();
    }

    private View ReadWhole(int sheet, int rows, int columns)
    {
        var worksheet = _worksheets[sheet];
        var raw = new List<List<string>>(rows);
        var shown = new List<List<string>>(rows);
        var formulas = new HashSet<(int, int)>();
        for (var r = 0; r < rows; r++)
        {
            var rawRow = new List<string>(columns);
            var shownRow = new List<string>(columns);
            for (var c = 0; c < columns; c++)
            {
                var cell = worksheet.Cell(r + 1, c + 1);
                if (cell.HasFormula) formulas.Add((r, c));
                rawRow.Add(CellText.Input(cell));
                shownRow.Add(Shown(sheet, r, c, cell));
            }
            raw.Add(rawRow);
            shown.Add(shownRow);
        }
        return new View(raw, shown, columns, formulas);
    }

    private View ReadChanged(int sheet, View view)
    {
        var worksheet = _worksheets[sheet];
        var raw = new List<List<string>>(view.Rows);
        var shown = new List<List<string>>(view.Shown);
        var formulas = view.Formulas;
        // 한 번 갈아 끼운 행은 다시 복사하지 않는다.
        var copied = new HashSet<int>();
        void Write(int r, int c, string? input, string display)
        {
            if (copied.Add(r))
            {
                raw[r] = [.. raw[r]];
                shown[r] = [.. shown[r]];
            }
            if (input is not null) raw[r][c] = input;
            shown[r][c] = display;
        }

        foreach (var (s, r, c) in _touched)
        {
            if (s != sheet || r >= raw.Count || c >= view.Columns) continue;
            var cell = worksheet.Cell(r + 1, c + 1);
            if (cell.HasFormula != formulas.Contains((r, c)))
            {
                if (ReferenceEquals(formulas, view.Formulas)) formulas = [.. formulas];
                if (cell.HasFormula) formulas.Add((r, c));
                else formulas.Remove((r, c));
            }
            Write(r, c, CellText.Input(cell), Shown(sheet, r, c, cell));
        }
        // 수식 하나를 계산하면 ClosedXML은 다시 계산할 수식을 통합 문서 전체에서 한꺼번에 계산하고 그 표시를 지운다.
        // 그래서 표시를 보고 고를 수 없고, 수식 칸마다 화면 글자를 다시 만들어 달라진 것만 갈아 끼운다.
        foreach (var (r, c) in formulas)
        {
            if (_touched.Contains((sheet, r, c))) continue;
            var text = Shown(sheet, r, c, worksheet.Cell(r + 1, c + 1));
            if (text != shown[r][c]) Write(r, c, null, text);
        }
        return new View(raw, shown, view.Columns, formulas);
    }

    /// <summary>
    /// 화면 글자. 다시 계산할 수식은 여기서 계산하고, 계산하지 못하면 엑셀이 저장해 둔 값이 있을 때 그것을, 없으면 표시를 돌려준다.
    /// </summary>
    private string Shown(int sheet, int row, int column, IXLCell cell)
    {
        if (!cell.HasFormula) return CellText.Shown(cell);
        var kept = _kept[sheet];
        var wasDirty = cell.NeedsRecalculation;
        if (Evaluate(cell))
        {
            if (wasDirty) kept.Remove((row, column));
            return kept.TryGetValue((row, column), out var stored) ? stored : CellText.Shown(cell);
        }
        _failed = true;
        return kept.TryGetValue((row, column), out var value) ? value : FailedMark;
    }
}
