using System.Collections.ObjectModel;
using System.ComponentModel;
using MediaPlayer.Core;

namespace MediaPlayer.App;

/// <summary>표 한 줄. 칸은 인덱서로 바인딩하고("[3]"), 칸이 바뀌면 "Item[]" 변경을 알린다.</summary>
public sealed class TableRow(List<string> cells) : INotifyPropertyChanged
{
    private int _number;

    public event PropertyChangedEventHandler? PropertyChanged;

    internal List<string> Cells { get; } = cells;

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
    /// 칸 글자. DataGrid는 한쪽 방향 바인딩이나 setter 없는 속성의 열을 읽기 전용으로 만들기 때문에 setter를 두지만,
    /// 실제 값은 실행 취소 기록을 남기도록 TableEditor.SetCell로만 바꾸고 바인딩이 되돌려 쓰는 값은 무시한다.
    /// </summary>
    public string this[int column]
    {
        get => column < Cells.Count ? Cells[column] : "";
        set { }
    }

    internal void Set(int column, string value)
    {
        Cells[column] = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
    }

    internal void InsertCell(int column, string value)
    {
        Cells.Insert(column, value);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
    }

    internal void RemoveCell(int column)
    {
        Cells.RemoveAt(column);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
    }
}

/// <summary>
/// 고칠 수 있는 표. 모든 변경은 되돌리기 기록(실행 취소/다시 실행)을 남기고,
/// 여러 칸을 한 번에 바꾸는 일(붙여넣기, 지우기)은 한 번의 되돌리기로 묶는다.
/// </summary>
public sealed class TableEditor
{
    private sealed record Edit(Action Redo, Action Undo);

    private readonly Stack<Edit> _undo = new();
    private readonly Stack<Edit> _redo = new();
    private readonly TableFile _source;
    private List<Edit>? _batch;
    private Edit? _saved;

    public TableEditor(TableFile source)
    {
        _source = source;
        ColumnCount = Math.Max(1, source.Rows.Count == 0 ? 1 : source.Rows.Max(r => r.Count));
        // 행마다 칸 수가 달라도 화면에서는 가장 긴 행에 맞춰 빈칸을 채운다.
        foreach (var row in source.Rows)
        {
            var cells = new List<string>(row);
            while (cells.Count < ColumnCount) cells.Add("");
            Rows.Add(new TableRow(cells));
        }
        if (Rows.Count == 0) Rows.Add(EmptyRow());
        Renumber(0);
    }

    public ObservableCollection<TableRow> Rows { get; } = [];

    public int ColumnCount { get; private set; }

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public bool IsDirty => (_undo.TryPeek(out var top) ? top : null) != _saved;

    /// <summary>열이 늘거나 줄었을 때. 화면은 열을 다시 만든다.</summary>
    public event EventHandler? ColumnsChanged;

    /// <summary>되돌리기 기록이나 저장 여부가 바뀌었을 때.</summary>
    public event EventHandler? StateChanged;

    public string Description => _source.Description;

    /// <summary>저장할 표. 지금 내용을 복사해서 돌려주므로 다른 스레드에서 써도 된다.</summary>
    public TableFile Snapshot() => new()
    {
        Rows = Rows.Select(r => new List<string>(r.Cells)).ToList(),
        Format = _source.Format,
        Description = _source.Description,
    };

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
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Redo()
    {
        if (!_redo.TryPop(out var edit)) return;
        edit.Redo();
        _undo.Push(edit);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>body 안에서 한 변경을 실행 취소 한 번으로 되돌릴 수 있게 묶는다.</summary>
    public void Batch(Action body)
    {
        if (_batch is not null)
        {
            body();
            return;
        }
        _batch = [];
        try
        {
            body();
        }
        finally
        {
            var edits = _batch;
            _batch = null;
            if (edits.Count > 0)
                Push(new Edit(
                    () => edits.ForEach(e => e.Redo()),
                    () => { for (var i = edits.Count - 1; i >= 0; i--) edits[i].Undo(); }));
        }
    }

    private void Apply(Edit edit)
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

    public void SetCell(int row, int column, string value)
    {
        if (row < 0 || column < 0) return;
        Batch(() =>
        {
            if (row >= Rows.Count) InsertRows(Rows.Count, row - Rows.Count + 1);
            if (column >= ColumnCount) InsertColumns(ColumnCount, column - ColumnCount + 1);
            var target = Rows[row];
            var old = target[column];
            if (old == value) return;
            Apply(new Edit(() => target.Set(column, value), () => target.Set(column, old)));
        });
    }

    public void InsertRows(int index, int count)
    {
        index = Math.Clamp(index, 0, Rows.Count);
        var added = Enumerable.Range(0, count).Select(_ => EmptyRow()).ToList();
        Apply(new Edit(
            () =>
            {
                for (var i = 0; i < added.Count; i++) Rows.Insert(index + i, added[i]);
                Renumber(index);
            },
            () =>
            {
                for (var i = 0; i < added.Count; i++) Rows.RemoveAt(index);
                Renumber(index);
            }));
    }

    public void DeleteRows(IEnumerable<int> indices)
    {
        var sorted = indices.Where(i => i >= 0 && i < Rows.Count).Distinct().Order().ToList();
        if (sorted.Count == 0) return;
        // 표에는 최소 한 줄을 남긴다.
        var removed = sorted.Select(i => (Index: i, Row: Rows[i])).ToList();
        var keepOne = removed.Count == Rows.Count;
        Batch(() =>
        {
            Apply(new Edit(
                () =>
                {
                    for (var i = removed.Count - 1; i >= 0; i--) Rows.RemoveAt(removed[i].Index);
                    Renumber(removed[0].Index);
                },
                () =>
                {
                    foreach (var (index, row) in removed) Rows.Insert(index, row);
                    Renumber(removed[0].Index);
                }));
            if (keepOne) InsertRows(0, 1);
        });
    }

    public void InsertColumns(int index, int count)
    {
        index = Math.Clamp(index, 0, ColumnCount);
        Apply(new Edit(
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
            }));
    }

    public void DeleteColumns(IEnumerable<int> indices)
    {
        var sorted = indices.Where(i => i >= 0 && i < ColumnCount).Distinct().Order().ToList();
        if (sorted.Count == 0) return;
        var keepOne = sorted.Count == ColumnCount;
        // 지운 칸 내용을 행마다 기억해 두었다가 실행 취소 때 되살린다.
        var saved = Rows.Select(r => (Row: r, Values: sorted.Select(c => r[c]).ToList())).ToList();
        Batch(() =>
        {
            Apply(new Edit(
                () =>
                {
                    foreach (var row in Rows)
                        for (var i = sorted.Count - 1; i >= 0; i--) row.RemoveCell(sorted[i]);
                    ColumnCount -= sorted.Count;
                    ColumnsChanged?.Invoke(this, EventArgs.Empty);
                },
                () =>
                {
                    foreach (var (row, values) in saved)
                        for (var i = 0; i < sorted.Count; i++) row.InsertCell(sorted[i], values[i]);
                    ColumnCount += sorted.Count;
                    ColumnsChanged?.Invoke(this, EventArgs.Empty);
                }));
            if (keepOne) InsertColumns(0, 1);
        });
    }

    private TableRow EmptyRow() => new(Enumerable.Repeat("", ColumnCount).ToList());

    private void Renumber(int from)
    {
        for (var i = Math.Max(0, from); i < Rows.Count; i++) Rows[i].Number = i + 1;
    }

    /// <summary>A, B, …, Z, AA, AB … 엑셀과 같은 열 이름.</summary>
    public static string ColumnName(int index)
    {
        var name = "";
        for (index++; index > 0; index = (index - 1) / 26) name = (char)('A' + (index - 1) % 26) + name;
        return name;
    }
}
