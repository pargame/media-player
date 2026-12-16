namespace RoboaEditor.Core;

/// <summary>CSV·엑셀 같은 표 파일을 읽고 쓰는 형식. 앱은 읽은 표를 고칠 수 있게 보여 주고, 저장할 때 같은 형식으로 되돌려 쓴다.</summary>
public interface ITableFormat : IPlugin
{
    /// <summary>파일을 읽는다. 백그라운드 스레드에서 불린다.</summary>
    TableFile Read(string path);

    /// <summary>
    /// 표를 파일로 쓴다. table.Format에 읽을 때의 인코딩·원본 통합 문서 같은 정보가 있으면 그대로 따른다.
    /// 저장할 내용의 기준은 table.Sheets의 칸 글자이고, table.Edits는 읽은 원본에서 거기까지 간 길이다.
    /// 칸 글자만으로 파일을 다 만들 수 있는 형식(CSV)은 Sheets를 쓰고, 칸 글자에 없는 것(서식, 수식 참조)을 지켜야 하는
    /// 형식(엑셀)은 원본에 Edits를 다시 적용한다.
    /// </summary>
    void Write(TableFile table, string path);
}

/// <summary>
/// 수식처럼 칸 사이에 계산이 있는 형식. 칸을 고칠 때마다 앱이 지금 표를 넘기면, 칸 글자와 화면 글자를 시트마다 다시 만들어 돌려준다.
/// 백그라운드 스레드에서 불리고, 저장(Write)과 겹쳐 불릴 수 있다.
/// </summary>
public interface ITableCalculator : ITableFormat
{
    TableCalculation Calculate(TableFile table);
}

/// <summary>다시 계산한 결과.</summary>
public sealed class TableCalculation
{
    /// <summary>
    /// 넘겨받은 table.Sheets와 같은 순서·모양의 시트. Rows는 지금 칸 글자(행·열을 넣고 빼서 옮겨진 수식 참조를 반영),
    /// Shown은 화면 글자다.
    /// </summary>
    public List<TableSheet> Sheets { get; init; } = [];

    /// <summary>계산하지 못한 수식이 있는 것처럼 사용자가 알아야 할 것. 상태 줄에 보여 준다. 없으면 null.</summary>
    public string? Notice { get; init; }
}

/// <summary>시트 하나 이상으로 된 표.</summary>
public sealed class TableFile
{
    public List<TableSheet> Sheets { get; init; } = [];

    /// <summary>칸 서식, 병합, 열 너비, 여러 시트를 담을 수 있는 형식인지. 아니면(CSV) 글자만 고칠 수 있다.</summary>
    public bool Formatted { get; init; }

    /// <summary>형식이 읽을 때 기억해 두는 정보(인코딩, 원본 통합 문서). 앱은 내용을 보지 않고 Write에 그대로 넘긴다.</summary>
    public object? Format { get; init; }

    /// <summary>상태 줄에 보여 줄 형식 설명(예: "UTF-8 · 쉼표").</summary>
    public string Description { get; init; } = "";

    /// <summary>
    /// 원래 확장자로는 다시 쓸 수 없을 때 저장할 확장자(예: .xls를 읽었으면 ".xlsx"). 앱은 저장할 때 이 확장자로 다른 이름 저장을 묻는다.
    /// </summary>
    public string? SaveExtension { get; init; }

    /// <summary>
    /// 앱이 저장·계산할 때 채운다. 읽은 뒤로 한 변경을 한 순서대로 담고, 읽은 원본에 이것을 차례로 다시 적용하면 Sheets와 같은 표가 된다.
    /// 엑셀처럼 행·열을 넣고 뺄 때 서식과 수식 참조를 함께 옮기는 형식은 이것을 따라 원본을 고친다.
    /// 앱은 같은 변경을 매번 같은 객체로 넘기므로, 형식은 앞서 받은 목록과 견주어 새로 늘어난 것만 적용할 수 있다.
    /// </summary>
    public List<TableEdit> Edits { get; init; } = [];

    /// <summary>이 형식으로 원본에 저장하면 빠지는 것이 있을 때 사용자에게 알릴 말(예: 차트). 없으면 null.</summary>
    public string? SaveWarning { get; init; }
}

/// <summary>행마다 칸 글자를 담은 시트. 행마다 칸 수가 달라도 된다.</summary>
public sealed class TableSheet
{
    public string Name { get; init; } = "";

    /// <summary>칸에 들어 있는 그대로의 글자. 수식은 "="로 시작한다. 칸을 고칠 때 편집 상자에 이 글자가 나온다.</summary>
    public List<List<string>> Rows { get; init; } = [];

    /// <summary>화면에 보일 글자(숫자 표시 형식, 수식 결과). Rows와 같은 모양이고, null이면 Rows를 그대로 보여 준다.</summary>
    public List<List<string>>? Shown { get; init; }

    /// <summary>칸 서식. Rows와 같은 모양이고, 서식이 없는 형식이면 null이다.</summary>
    public List<List<CellStyle>>? Styles { get; init; }

    /// <summary>합친 칸들. 서로 겹치지 않는다.</summary>
    public List<CellRange> Merges { get; init; } = [];

    /// <summary>열 너비(1/96인치)와 행 높이(1/96인치). 파일이 정하지 않은 것은 null이고, 화면이 내용에 맞춘다.</summary>
    public List<double?> ColumnWidths { get; init; } = [];
    public List<double?> RowHeights { get; init; } = [];
}

/// <summary>표에 한 변경 하나. 시트·행·열 번호는 0부터 세고, 변경하기 직전 표를 기준으로 한다.</summary>
public abstract record TableEdit(int Sheet);

/// <summary>칸에 글자를 넣는다. 빈 글자는 내용 지우기다.</summary>
public sealed record SetCellEdit(int Sheet, int Row, int Column, string Text) : TableEdit(Sheet);

/// <summary>
/// 다른 칸의 내용과 서식을 복사해 넣는다(복사·붙여넣기, 아래로·오른쪽으로 채우기). 수식을 다루는 형식은 엑셀처럼 상대 참조를
/// 옮긴 만큼 고쳐 넣고, 값은 숫자·날짜·글자 종류 그대로 넣는다.
/// </summary>
public sealed record CopyCellEdit(int Sheet, int Row, int Column, int SourceSheet, int SourceRow, int SourceColumn) : TableEdit(Sheet);

/// <summary>index 자리에 빈 행 count개를 넣는다.</summary>
public sealed record InsertRowsEdit(int Sheet, int Index, int Count) : TableEdit(Sheet);

/// <summary>행들을 지운다. Indices는 오름차순이다.</summary>
public sealed record DeleteRowsEdit(int Sheet, IReadOnlyList<int> Indices) : TableEdit(Sheet);

/// <summary>index 자리에 빈 열 count개를 넣는다.</summary>
public sealed record InsertColumnsEdit(int Sheet, int Index, int Count) : TableEdit(Sheet);

/// <summary>열들을 지운다. Indices는 오름차순이다.</summary>
public sealed record DeleteColumnsEdit(int Sheet, IReadOnlyList<int> Indices) : TableEdit(Sheet);

/// <summary>범위의 서식을 바꾼다.</summary>
public sealed record StyleEdit(int Sheet, CellRange Range, CellStyleChange Change) : TableEdit(Sheet);

/// <summary>범위를 한 칸으로 합친다. 왼쪽 위 칸의 내용만 남는다(나머지를 비우는 것은 따로 SetCellEdit로 온다).</summary>
public sealed record MergeEdit(int Sheet, CellRange Range) : TableEdit(Sheet);

/// <summary>합친 칸을 다시 나눈다. Range는 합칠 때와 같은 범위다.</summary>
public sealed record UnmergeEdit(int Sheet, CellRange Range) : TableEdit(Sheet);

/// <summary>열 너비(1/96인치)를 정한다. null이면 기본 너비로 돌린다.</summary>
public sealed record ColumnWidthEdit(int Sheet, int Column, double? Width) : TableEdit(Sheet);

/// <summary>범위의 행 순서를 바꾼다. Order[i]는 정렬한 뒤 i번째 줄에 올, 정렬하기 전 줄의 번호(범위 안에서 0부터)다. 내용과 서식이 함께 옮겨진다.</summary>
public sealed record ReorderRowsEdit(int Sheet, CellRange Range, IReadOnlyList<int> Order) : TableEdit(Sheet);

/// <summary>Sheet 자리에 빈 시트를 넣는다.</summary>
public sealed record AddSheetEdit(int Sheet, string Name) : TableEdit(Sheet);

public sealed record DeleteSheetEdit(int Sheet) : TableEdit(Sheet);

public sealed record RenameSheetEdit(int Sheet, string Name) : TableEdit(Sheet);
