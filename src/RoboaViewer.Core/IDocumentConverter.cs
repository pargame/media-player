namespace RoboaViewer.Core;

/// <summary>
/// 문서를 다른 문서 형식으로 바꿔 저장하는 변환기. Extensions는 바꿀 수 있는 원본 확장자이고, 바꾼 결과는 TargetExtension 형식이다.
/// </summary>
public interface IDocumentConverter : IPlugin
{
    /// <summary>바꾼 결과의 확장자(예: ".hwpx").</summary>
    string TargetExtension { get; }

    /// <summary>메뉴와 저장 창에 보일 결과 형식 이름(예: "한글 문서(HWPX)").</summary>
    string TargetName { get; }

    /// <summary>
    /// source를 바꿔 output에 쓴다. 어느 스레드에서 불러도 된다. progress에는 0~1 사이 값을 알린다.
    /// 실패하면 예외를 던지고 output은 건드리지 않는다.
    /// </summary>
    Task ConvertAsync(string source, string output, IProgress<double>? progress, CancellationToken cancellationToken);
}
