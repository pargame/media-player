namespace RoboaEditor.Core;

public enum EncodeFormat { Mp4, Gif }

/// <summary>
/// Start와 Duration은 초 단위이고, Duration이 null이면 끝까지 바꾼다.
/// Fps와 Width는 GIF에만 쓴다. null이면 엔진의 기본값을, Width가 0이면 원본 너비를 쓴다. Width는 원본보다 크게 늘리지 않는다.
/// </summary>
public sealed record EncodeRequest(string Source, string Output, EncodeFormat Format, double Start = 0, double? Duration = null,
    int? Fps = null, int? Width = null);

/// <summary>동영상·움직이는 사진을 다른 형식으로 바꾸는 엔진. Extensions는 읽을 수 있는 원본 확장자다.</summary>
public interface IVideoEncoder : IPlugin
{
    /// <summary>어느 스레드에서 불러도 된다. progress에는 0~1 사이 값을 알린다. 실패하면 예외를 던진다.</summary>
    Task EncodeAsync(EncodeRequest request, IProgress<double>? progress, CancellationToken cancellationToken);
}
