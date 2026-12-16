using RoboaEditor.Core;

namespace RoboaEditor.App;

/// <summary>범위에 긋는 테두리의 모양.</summary>
public enum BorderPlace { None, All, Outside, Top, Bottom, Left, Right }

// 시트의 서식, 병합, 열 너비, 정렬.
public sealed partial class TableSheetEditor
{
    // 목록을 고치지 않고 통째로 바꿔 끼운다. 실행 취소는 앞의 목록으로 되돌리기만 하면 된다.
    private List<CellRange> _merges;
    private readonly List<double?> _widths;

    public IReadOnlyList<CellRange> Merges => _merges;

    /// <summary>정해 둔 열 너비(1/96인치). 정하지 않았으면 null이고 화면이 내용에 맞춘다.</summary>
    public double? WidthOf(int column) => column < _widths.Count ? _widths[column] : null;

    public CellStyle StyleAt(int row, int column) => Rows[row].Look[column];

    /// <summary>그 칸이 든 병합 범위. 합친 칸이 아니면 null.</summary>
    public CellRange? MergeAt(int row, int column)
    {
        foreach (var merge in _merges)
            if (merge.Contains(row, column)) return merge;
        return null;
    }

    private CellRange Inside(CellRange range)
    {
        var (top, left) = (Math.Clamp(range.Top, 0, Rows.Count - 1), Math.Clamp(range.Left, 0, ColumnCount - 1));
        return new CellRange(top, left, Math.Min(range.Bottom, Rows.Count - 1) - top + 1, Math.Min(range.Right, ColumnCount - 1) - left + 1);
    }

    public void SetStyle(CellRange range, CellStyleChange change)
    {
        range = Inside(range);
        var old = range.Cells().Select(at => StyleAt(at.Row, at.Column)).ToList();
        // 같은 서식이던 칸은 바뀐 뒤에도 같은 객체를 나눠 쓴다.
        var changed = new Dictionary<CellStyle, CellStyle>();
        foreach (var style in old) changed.TryAdd(style, change.On(style));
        if (changed.All(pair => pair.Key == pair.Value)) return;
        Apply([new StyleEdit(Index, range, change)], () => Put(style => changed[style]), () => Put(style => style));

        void Put(Func<CellStyle, CellStyle> pick)
        {
            var i = 0;
            foreach (var (row, column) in range.Cells()) Rows[row].SetStyle(column, pick(old[i++]));
        }
    }

    public void SetBorder(CellRange range, BorderPlace place, CellEdge edge) => _owner.Batch(() =>
    {
        range = Inside(range);
        CellRange Row(int row) => range with { Top = row, Rows = 1 };
        CellRange Column(int column) => range with { Left = column, Columns = 1 };
        void Top() => SetStyle(Row(range.Top), new() { Top = edge });
        void Bottom() => SetStyle(Row(range.Bottom), new() { Bottom = edge });
        void Left() => SetStyle(Column(range.Left), new() { Left = edge });
        void Right() => SetStyle(Column(range.Right), new() { Right = edge });
        switch (place)
        {
            case BorderPlace.None:
                SetStyle(range, new() { Left = default(CellEdge), Top = default(CellEdge), Right = default(CellEdge), Bottom = default(CellEdge) });
                break;
            case BorderPlace.All: SetStyle(range, new() { Left = edge, Top = edge, Right = edge, Bottom = edge }); break;
            case BorderPlace.Outside: Top(); Bottom(); Left(); Right(); break;
            case BorderPlace.Top: Top(); break;
            case BorderPlace.Bottom: Bottom(); break;
            case BorderPlace.Left: Left(); break;
            case BorderPlace.Right: Right(); break;
        }
    });

    /// <summary>범위를 한 칸으로 합친다. 엑셀처럼 처음 나오는 내용 하나만 왼쪽 위 칸에 남긴다. 걸쳐 있던 병합은 먼저 푼다.</summary>
    public void Merge(CellRange range)
    {
        range = Inside(range);
        if (range is { Rows: 1, Columns: 1 }) return;
        _owner.Batch(() =>
        {
            Unmerge(range);
            var filled = range.Cells().Where(at => Rows[at.Row].Cells[at.Column].Length > 0).ToList();
            if (filled.Count > 0 && filled[0] != (range.Top, range.Left))
                SetCell(range.Top, range.Left, Rows[filled[0].Row].Cells[filled[0].Column]);
            foreach (var (row, column) in filled)
                if ((row, column) != (range.Top, range.Left)) SetCell(row, column, "");
            var (before, after) = (_merges, _merges.Append(range).ToList());
            Apply([new MergeEdit(Index, range)], () => UseMerges(after), () => UseMerges(before));
        });
    }

    /// <summary>범위에 걸친 병합을 모두 푼다.</summary>
    public void Unmerge(CellRange range) => _owner.Batch(() =>
    {
        foreach (var merge in _merges.Where(m => m.Overlaps(range)).ToList())
        {
            var (before, after) = (_merges, _merges.Where(m => m != merge).ToList());
            Apply([new UnmergeEdit(Index, merge)], () => UseMerges(after), () => UseMerges(before));
        }
    });

    public void SetColumnWidth(int column, double? width)
    {
        var old = _widths[column];
        if (old == width) return;
        void Put(double? value)
        {
            _widths[column] = value;
            ColumnsChanged?.Invoke(this, EventArgs.Empty);
        }
        Apply([new ColumnWidthEdit(Index, column, width)], () => Put(width), () => Put(old));
    }

    /// <summary>
    /// 그 칸을 둘러싼, 빈 줄과 빈 열로 떨어져 있는 표 한 덩어리. 첫 줄이 제목으로 보이면(글자뿐이고 아래에는 숫자가 있으면) 뺀다.
    /// </summary>
    public CellRange DataAround(int row, int column)
    {
        bool Filled(int r, int c) => Rows[r][c].Length > 0;
        bool RowFilled(int r, int from, int to) => Enumerable.Range(from, to - from + 1).Any(c => Filled(r, c));
        bool ColumnFilled(int c, int from, int to) => Enumerable.Range(from, to - from + 1).Any(r => Filled(r, c));
        int top = row, bottom = row, left = column, right = column;
        for (var grew = true; grew;)
        {
            grew = false;
            if (top > 0 && RowFilled(top - 1, left, right)) (top, grew) = (top - 1, true);
            if (bottom + 1 < Rows.Count && RowFilled(bottom + 1, left, right)) (bottom, grew) = (bottom + 1, true);
            if (left > 0 && ColumnFilled(left - 1, top, bottom)) (left, grew) = (left - 1, true);
            if (right + 1 < ColumnCount && ColumnFilled(right + 1, top, bottom)) (right, grew) = (right + 1, true);
        }
        bool Number(int r, int c) => TableText.TryParseNumber(Rows[r][c], out _);
        var columns = Enumerable.Range(left, right - left + 1).ToList();
        var titled = bottom > top && columns.All(c => !Number(top, c)) && columns.Any(c => Enumerable.Range(top + 1, bottom - top).Any(r => Number(r, c)));
        if (titled) top++;
        return new(top, left, bottom - top + 1, right - left + 1);
    }

    /// <summary>
    /// 범위의 행을 column 열의 값으로 정렬한다. 숫자가 글자보다 앞이고 빈칸은 늘 맨 뒤다. 합친 칸이 걸쳐 있으면 정렬하지 않고 false.
    /// </summary>
    public bool Sort(CellRange range, int column, bool descending)
    {
        range = Inside(range);
        if (_merges.Any(m => m.Overlaps(range) && m.Rows > 1)) return false;
        var keys = Enumerable.Range(0, range.Rows).Select(r => Rows[range.Top + r][column]).ToList();
        int Compare(int a, int b)
        {
            var (x, y) = (keys[a], keys[b]);
            if (x.Length == 0 || y.Length == 0) return (x.Length == 0).CompareTo(y.Length == 0);
            var (xNumber, yNumber) = (TableText.TryParseNumber(x, out var p), TableText.TryParseNumber(y, out var q));
            var order = xNumber && yNumber ? p.CompareTo(q)
                : xNumber != yNumber ? yNumber.CompareTo(xNumber)
                : string.Compare(x, y, StringComparison.CurrentCultureIgnoreCase);
            return descending ? -order : order;
        }
        var order = Enumerable.Range(0, range.Rows).Order(Comparer<int>.Create(Compare)).ToList();
        if (order.Select((from, to) => from == to).All(same => same)) return true;
        var columns = Enumerable.Range(range.Left, range.Columns).ToList();
        var old = Enumerable.Range(range.Top, range.Rows)
            .Select(r => columns.Select(c => (Cell: Rows[r].Cells[c], Shown: Rows[r][c], Style: Rows[r].Styles[c])).ToList()).ToList();
        void Put(Func<int, int> from)
        {
            for (var r = 0; r < range.Rows; r++)
                for (var c = 0; c < columns.Count; c++)
                {
                    var (cell, shown, style) = old[from(r)][c];
                    Rows[range.Top + r].Set(columns[c], cell, shown);
                    Rows[range.Top + r].SetStyle(columns[c], style);
                }
        }
        Apply([new ReorderRowsEdit(Index, range, order)], () => Put(r => order[r]), () => Put(r => r));
        return true;
    }

    private void UseMerges(List<CellRange> merges)
    {
        if (ReferenceEquals(_merges, merges)) return;
        var changed = _merges.Except(merges).Concat(merges.Except(_merges)).ToList();
        _merges = merges;
        foreach (var row in changed.SelectMany(m => Enumerable.Range(m.Top, m.Rows)).Where(r => r < Rows.Count).Distinct().ToList()) Rows[row].Redraw();
    }

    /// <summary>index 자리에 행(열)을 넣었을 때의 병합 범위. 가운데에 넣으면 그만큼 늘어난다.</summary>
    private static List<CellRange> Shifted(List<CellRange> merges, int index, int count, bool rows) => merges.Select(m =>
    {
        var (first, last) = rows ? (m.Top, m.Bottom) : (m.Left, m.Right);
        if (index > last) return m;
        if (index <= first) return rows ? m with { Top = m.Top + count } : m with { Left = m.Left + count };
        return rows ? m with { Rows = m.Rows + count } : m with { Columns = m.Columns + count };
    }).ToList();

    /// <summary>행(열)들을 지웠을 때의 병합 범위. 한 칸만 남거나 다 지워진 것은 빠진다.</summary>
    private static List<CellRange> Without(List<CellRange> merges, List<int> removed, bool rows) => merges.Select(m =>
    {
        var (first, size) = rows ? (m.Top, m.Rows) : (m.Left, m.Columns);
        var before = removed.Count(i => i < first);
        var inside = removed.Count(i => i >= first && i < first + size);
        return rows ? m with { Top = first - before, Rows = size - inside } : m with { Left = first - before, Columns = size - inside };
    }).Where(m => m is { Rows: > 0, Columns: > 0 } and not { Rows: 1, Columns: 1 }).ToList();
}
