using System.Collections.ObjectModel;
using System.ComponentModel;
using RoboaEditor.Core;

namespace RoboaEditor.App;

/// <summary>
/// 표 한 줄. 화면 글자는 인덱서로("[3]"), 칸을 고칠 때 편집 상자에 넣을 글자는 Input으로("Input[3]") 바인딩한다.
/// 칸이 바뀌면 "Item[]" 변경을 알린다.
/// </summary>
public sealed class TableRow : INotifyPropertyChanged
{
    private int _number;

    public TableRow(List<string> cells, List<string>? shown)
    {
        Cells = cells;
        Shown = shown;
        Input = new TableRowInput(this);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>칸에 들어 있는 그대로의 글자(수식은 "="로 시작).</summary>
    internal List<string> Cells { get; }

    /// <summary>화면 글자(숫자 표시 형식, 수식 결과). null이면 Cells를 그대로 보여 준다.</summary>
    internal List<string>? Shown { get; }

    public TableRowInput Input { get; }

    /// <summary>화면 왼쪽에 보이는 1부터 시작하는 행 번호.</summary>
    public int Number
    {
        get => _number;
        set
        {
            if (_number == value) return;
            _number = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Number)));
        }
    }

    /// <summary>
    /// 화면 글자. DataGrid는 한쪽 방향 바인딩이나 setter 없는 속성의 열을 읽기 전용으로 만들기 때문에 setter를 두지만,
    /// 실제 값은 실행 취소 기록을 남기도록 TableSheetEditor.SetCell로만 바꾸고 바인딩이 되돌려 쓰는 값은 무시한다.
    /// </summary>
    public string this[int column]
    {
        get => Shown is { } shown && column < shown.Count ? shown[column] : column < Cells.Count ? Cells[column] : "";
        set { }
    }

    internal void Set(int column, string value, string shown)
    {
        Cells[column] = value;
        if (Shown is not null) Shown[column] = shown;
        Changed();
    }

    internal void InsertCell(int column, string value)
    {
        Cells.Insert(column, value);
        Shown?.Insert(column, value);
        Changed();
    }

    internal void RemoveCell(int column)
    {
        Cells.RemoveAt(column);
        Shown?.RemoveAt(column);
        Changed();
    }

    /// <summary>형식이 다시 계산한 칸 글자와 화면 글자로 바꾼다. 실행 취소 기록은 남기지 않는다.</summary>
    internal void Refresh(List<string> cells, List<string> shown)
    {
        if (Shown is null || cells.Count != Cells.Count || shown.Count != Shown.Count) return;
        if (Cells.SequenceEqual(cells) && Shown.SequenceEqual(shown)) return;
        for (var i = 0; i < cells.Count; i++)
        {
            Cells[i] = cells[i];
            Shown[i] = shown[i];
        }
        Changed();
    }

    private void Changed() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
}

/// <summary>칸을 고칠 때 편집 상자에 넣을 글자. 바인딩이 편집 가능하도록 setter를 두지만 되돌려 쓰는 값은 무시한다.</summary>
public sealed class TableRowInput(TableRow row)
{
    public string this[int column]
    {
        get => column < row.Cells.Count ? row.Cells[column] : "";
        set { }
    }
}

/// <summary>
/// 고칠 수 있는 표(시트 여러 개). 모든 변경은 되돌리기 기록(실행 취소/다시 실행)을 남기고,
/// 여러 칸을 한 번에 바꾸는 일(붙여넣기, 지우기)은 한 번의 되돌리기로 묶는다.
/// 되돌리기 기록에는 형식에 넘길 변경(TableEdit)도 함께 남겨서, 저장할 때 읽은 뒤로 남은 변경을 순서대로 넘긴다.
/// </summary>
public sealed class TableEditor
{
    internal sealed record Edit(TableSheetEditor Sheet, List<TableEdit> Changes, Action Redo, Action Undo);

    private readonly Stack<Edit> _undo = new();
    private readonly Stack<Edit> _redo = new();
    private readonly TableFile _source;
    private List<Edit>? _batch;
    private Edit? _saved;

    public TableEditor(TableFile source)
    {
        _source = source;
        var sheets = source.Sheets.Count > 0 ? source.Sheets : [new TableSheet()];
        Sheets = sheets.Select((sheet, i) => new TableSheetEditor(this, i, sheet)).ToList();
    }

    public IReadOnlyList<TableSheetEditor> Sheets { get; }

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public bool IsDirty => (_undo.TryPeek(out var top) ? top : null) != _saved;

    /// <summary>되돌리기 기록이나 저장 여부가 바뀌었을 때.</summary>
    public event EventHandler? StateChanged;

    /// <summary>실행 취소·다시 실행으로 시트가 바뀌었을 때. 화면은 그 시트를 보여 준다.</summary>
    public event EventHandler<TableSheetEditor>? Reverted;

    public string Description => _source.Description;
    public string? SaveExtension => _source.SaveExtension;
    public string? SaveWarning => _source.SaveWarning;

    /// <summary>저장·계산할 표. 지금 내용을 복사해서 돌려주므로 다른 스레드에서 써도 된다.</summary>
    public TableFile Snapshot() => new()
    {
        Sheets = Sheets.Select(s => new TableSheet { Name = s.Name, Rows = s.Rows.Select(r => new List<string>(r.Cells)).ToList() }).ToList(),
        Format = _source.Format,
        Description = _source.Description,
        SaveExtension = _source.SaveExtension,
        SaveWarning = _source.SaveWarning,
        // Stack은 맨 위(가장 최근)부터 돌므로 뒤집어서 한 순서대로 넘긴다.
        Edits = _undo.Reverse().SelectMany(e => e.Changes).ToList(),
    };

    /// <summary>형식이 다시 계산한 칸 글자·화면 글자를 넣는다. 계산을 맡긴 뒤로 표 모양이 바뀌었으면 맞는 시트만 넣는다.</summary>
    public void ApplyCalculated(IReadOnlyList<TableSheet> sheets)
    {
        for (var i = 0; i < sheets.Count && i < Sheets.Count; i++)
        {
            var (sheet, result) = (Sheets[i], sheets[i]);
            if (result.Shown is not { } shown || result.Rows.Count != sheet.Rows.Count) continue;
            for (var r = 0; r < result.Rows.Count; r++) sheet.Rows[r].Refresh(result.Rows[r], shown[r]);
        }
    }

    public void MarkSaved()
    {
        _saved = _undo.TryPeek(out var top) ? top : null;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Undo()
    {
        if (!_undo.TryPop(out var edit)) return;
        edit.Undo();
        _redo.Push(edit);
        Reverted?.Invoke(this, edit.Sheet);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Redo()
    {
        if (!_redo.TryPop(out var edit)) return;
        edit.Redo();
        _undo.Push(edit);
        Reverted?.Invoke(this, edit.Sheet);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// body 안에서 한 변경을 실행 취소 한 번으로 되돌릴 수 있게 묶는다. body가 도중에 실패하면 그때까지 한 변경을 되돌리고
    /// 기록도 남기지 않아서, 묶음은 다 들어가거나 하나도 들어가지 않는다.
    /// </summary>
    public void Batch(Action body)
    {
        if (_batch is not null)
        {
            body();
            return;
        }
        _batch = [];
        var done = false;
        try
        {
            body();
            done = true;
        }
        finally
        {
            var edits = _batch;
            _batch = null;
            if (!done)
                for (var i = edits.Count - 1; i >= 0; i--) edits[i].Undo();
            else if (edits.Count > 0)
                Push(new Edit(
                    edits[0].Sheet,
                    edits.SelectMany(e => e.Changes).ToList(),
                    () => edits.ForEach(e => e.Redo()),
                    () => { for (var i = edits.Count - 1; i >= 0; i--) edits[i].Undo(); }));
        }
    }

    internal void Apply(Edit edit)
    {
        edit.Redo();
        if (_batch is not null) _batch.Add(edit);
        else Push(edit);
    }

    private void Push(Edit edit)
    {
        _undo.Push(edit);
        _redo.Clear();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>A, B, …, Z, AA, AB … 엑셀과 같은 열 이름.</summary>
    public static string ColumnName(int index)
    {
        var name = "";
        for (index++; index > 0; index = (index - 1) / 26) name = (char)('A' + (index - 1) % 26) + name;
        return name;
    }
}

/// <summary>표의 시트 하나. 바꾸는 일은 모두 TableEditor의 되돌리기 기록을 거친다.</summary>
public sealed class TableSheetEditor
{
    private readonly TableEditor _owner;
    private readonly bool _calculated;

    internal TableSheetEditor(TableEditor owner, int index, TableSheet sheet)
    {
        _owner = owner;
        Index = index;
        Name = sheet.Name;
        _calculated = sheet.Shown is not null;
        ColumnCount = Math.Max(1, sheet.Rows.Count == 0 ? 1 : sheet.Rows.Max(r => r.Count));
        // 행마다 칸 수가 달라도 화면에서는 가장 긴 행에 맞춰 빈칸을 채운다.
        for (var r = 0; r < sheet.Rows.Count; r++)
        {
            var cells = Pad(new List<string>(sheet.Rows[r]));
            var shown = sheet.Shown is { } s && r < s.Count ? Pad(new List<string>(s[r])) : null;
            Rows.Add(new TableRow(cells, shown ?? (_calculated ? new List<string>(cells) : null)));
        }
        if (Rows.Count == 0) Rows.Add(EmptyRow());
        Renumber(0);
    }

    public int Index { get; }

    public string Name { get; }

    public ObservableCollection<TableRow> Rows { get; } = [];

    public int ColumnCount { get; private set; }

    /// <summary>열이 늘거나 줄었을 때. 화면은 열을 다시 만든다.</summary>
    public event EventHandler? ColumnsChanged;

    public void SetCell(int row, int column, string value)
    {
        if (row < 0 || column < 0) return;
        _owner.Batch(() =>
        {
            Grow(row, column);
            var target = Rows[row];
            var old = target.Cells[column];
            if (old == value) return;
            var oldShown = target[column];
            // 계산하는 형식이면 다시 계산이 끝날 때까지 입력한 글자를 그대로 보여 준다.
            Apply([new SetCellEdit(Index, row, column, value)],
                () => target.Set(column, value, value),
                () => target.Set(column, old, oldShown));
        });
    }

    /// <summary>
    /// 다른 칸의 내용을 복사해 넣는다(복사해 붙여넣기, 채우기). 수식을 다루는 형식에서는 다시 계산이 끝나면
    /// 옮긴 만큼 참조를 고친 수식으로 칸 글자가 바뀐다.
    /// </summary>
    public void CopyCell(int row, int column, TableSheetEditor source, int sourceRow, int sourceColumn)
    {
        if (row < 0 || column < 0 || sourceRow < 0 || sourceColumn < 0) return;
        if (sourceRow >= source.Rows.Count || sourceColumn >= source.ColumnCount) return;
        if (source == this && row == sourceRow && column == sourceColumn) return;
        var from = source.Rows[sourceRow];
        var (value, shown) = (from.Cells[sourceColumn], from[sourceColumn]);
        _owner.Batch(() =>
        {
            Grow(row, column);
            var target = Rows[row];
            var (old, oldShown) = (target.Cells[column], target[column]);
            Apply([new CopyCellEdit(Index, row, column, source.Index, sourceRow, sourceColumn)],
                () => target.Set(column, value, shown),
                () => target.Set(column, old, oldShown));
        });
    }

    // 표 밖의 칸에 넣으려 하면 거기까지 행·열을 늘린다. 끝에 붙이므로 이미 있는 칸의 자리는 바뀌지 않는다.
    private void Grow(int row, int column)
    {
        if (row >= Rows.Count) InsertRows(Rows.Count, row - Rows.Count + 1);
        if (column >= ColumnCount) InsertColumns(ColumnCount, column - ColumnCount + 1);
    }

    public void InsertRows(int index, int count)
    {
        index = Math.Clamp(index, 0, Rows.Count);
        var added = Enumerable.Range(0, count).Select(_ => EmptyRow()).ToList();
        Apply([new InsertRowsEdit(Index, index, count)],
            () =>
            {
                for (var i = 0; i < added.Count; i++) Rows.Insert(index + i, added[i]);
                Renumber(index);
            },
            () =>
            {
                for (var i = 0; i < added.Count; i++) Rows.RemoveAt(index);
                Renumber(index);
            });
    }

    public void DeleteRows(IEnumerable<int> indices)
    {
        var sorted = indices.Where(i => i >= 0 && i < Rows.Count).Distinct().Order().ToList();
        if (sorted.Count == 0) return;
        // 표에는 최소 한 줄을 남긴다.
        var removed = sorted.Select(i => (Index: i, Row: Rows[i])).ToList();
        var keepOne = removed.Count == Rows.Count;
        _owner.Batch(() =>
        {
            Apply([new DeleteRowsEdit(Index, sorted)],
                () =>
                {
                    for (var i = removed.Count - 1; i >= 0; i--) Rows.RemoveAt(removed[i].Index);
                    Renumber(removed[0].Index);
                },
                () =>
                {
                    foreach (var (index, row) in removed) Rows.Insert(index, row);
                    Renumber(removed[0].Index);
                });
            if (keepOne) InsertRows(0, 1);
        });
    }

    public void InsertColumns(int index, int count)
    {
        index = Math.Clamp(index, 0, ColumnCount);
        Apply([new InsertColumnsEdit(Index, index, count)],
            () =>
            {
                foreach (var row in Rows)
                    for (var i = 0; i < count; i++) row.InsertCell(index, "");
                ColumnCount += count;
                ColumnsChanged?.Invoke(this, EventArgs.Empty);
            },
            () =>
            {
                foreach (var row in Rows)
                    for (var i = 0; i < count; i++) row.RemoveCell(index);
                ColumnCount -= count;
                ColumnsChanged?.Invoke(this, EventArgs.Empty);
            });
    }

    public void DeleteColumns(IEnumerable<int> indices)
    {
        var sorted = indices.Where(i => i >= 0 && i < ColumnCount).Distinct().Order().ToList();
        if (sorted.Count == 0) return;
        var keepOne = sorted.Count == ColumnCount;
        // 지운 칸 내용을 행마다 기억해 두었다가 실행 취소 때 되살린다.
        var saved = Rows.Select(r => (Row: r, Cells: sorted.Select(c => r.Cells[c]).ToList(), Shown: sorted.Select(c => r[c]).ToList())).ToList();
        _owner.Batch(() =>
        {
            Apply([new DeleteColumnsEdit(Index, sorted)],
                () =>
                {
                    foreach (var row in Rows)
                        for (var i = sorted.Count - 1; i >= 0; i--) row.RemoveCell(sorted[i]);
                    ColumnCount -= sorted.Count;
                    ColumnsChanged?.Invoke(this, EventArgs.Empty);
                },
                () =>
                {
                    foreach (var (row, cells, shown) in saved)
                        for (var i = 0; i < sorted.Count; i++)
                        {
                            row.InsertCell(sorted[i], cells[i]);
                            row.Set(sorted[i], cells[i], shown[i]);
                        }
                    ColumnCount += sorted.Count;
                    ColumnsChanged?.Invoke(this, EventArgs.Empty);
                });
            if (keepOne) InsertColumns(0, 1);
        });
    }

    private void Apply(List<TableEdit> changes, Action redo, Action undo) => _owner.Apply(new TableEditor.Edit(this, changes, redo, undo));

    private List<string> Pad(List<string> cells)
    {
        while (cells.Count < ColumnCount) cells.Add("");
        return cells;
    }

    private TableRow EmptyRow()
    {
        var cells = Enumerable.Repeat("", ColumnCount).ToList();
        return new TableRow(cells, _calculated ? new List<string>(cells) : null);
    }

    private void Renumber(int from)
    {
        for (var i = Math.Max(0, from); i < Rows.Count; i++) Rows[i].Number = i + 1;
    }
}
