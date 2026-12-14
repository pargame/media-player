namespace MediaPlayer.Core;

/// <summary>CSV 같은 표 파일을 읽고 쓰는 형식. 앱은 읽은 표를 고칠 수 있게 보여 주고, 저장할 때 같은 형식으로 되돌려 쓴다.</summary>
public interface ITableFormat : IPlugin
{
    /// <summary>파일을 읽는다. 백그라운드 스레드에서 불린다.</summary>
    TableFile Read(string path);

    /// <summary>표를 파일로 쓴다. table.Format에 읽을 때의 인코딩·구분자 같은 정보가 있으면 그대로 따른다.</summary>
    void Write(TableFile table, string path);
}

/// <summary>행마다 칸 글자를 담은 표. 행마다 칸 수가 달라도 된다.</summary>
public sealed class TableFile
{
    public List<List<string>> Rows { get; init; } = [];

    /// <summary>형식이 읽을 때 기억해 두는 정보(인코딩, 구분자, 줄바꿈). 앱은 내용을 보지 않고 Write에 그대로 넘긴다.</summary>
    public object? Format { get; init; }

    /// <summary>상태 줄에 보여 줄 형식 설명(예: "UTF-8 · 쉼표").</summary>
    public string Description { get; init; } = "";
}
