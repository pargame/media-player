using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using RoboaEditor.Core;

namespace RoboaEditor.Plugin.Mpv;

/// <summary>
/// libmpv의 인코딩 모드(o 옵션)로 파일을 바꾼다. 창 없이 돌기 때문에 재생 쪽과 달리
/// UI 스레드와 서로 기다릴 일이 없고, 변환마다 mpv 인스턴스를 새로 만든다.
/// </summary>
public sealed class MpvEncoder : IVideoEncoder
{
    private const int GifFps = 15;
    private const int GifMaxWidth = 480;

    public string Name => "mpv 변환기";

    public IReadOnlyCollection<string> Extensions { get; } =
    [
        ".mp4", ".m4v", ".mkv", ".webm", ".avi", ".mov", ".wmv", ".flv", ".ts", ".m2ts", ".mts",
        ".mpg", ".mpeg", ".vob", ".3gp", ".ogv", ".rmvb", ".gif",
    ];

    public Task EncodeAsync(EncodeRequest request, IProgress<double>? progress, CancellationToken cancellationToken) =>
        Task.Factory.StartNew(() => Encode(request, progress, cancellationToken), cancellationToken,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private static void Encode(EncodeRequest request, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var ctx = LibMpv.mpv_create();
        if (ctx == IntPtr.Zero) throw new InvalidOperationException("mpv_create 실패");
        var completed = false;
        try
        {
            foreach (var (name, value) in Options(request)) SetOption(ctx, name, value);
            var code = LibMpv.mpv_initialize(ctx);
            if (code < 0) throw new InvalidOperationException($"mpv_initialize: {LibMpv.ErrorString(code)}");

            LibMpv.mpv_observe_property(ctx, 0, "time-pos", LibMpv.FormatDouble);
            LibMpv.mpv_observe_property(ctx, 0, "duration", LibMpv.FormatDouble);
            Command(ctx, "loadfile", request.Source);

            double position = 0, total = request.Duration ?? 0;
            int? endReason = null, endError = null;
            using var cancel = cancellationToken.Register(() => Command(ctx, "quit"));
            while (true)
            {
                var ev = LibMpv.mpv_wait_event(ctx, 0.5);
                var id = Marshal.ReadInt32(ev);
                var data = Marshal.ReadIntPtr(ev, 16);
                if (id == LibMpv.EventShutdown) break;
                if (id == LibMpv.EventEndFile)
                {
                    endReason = Marshal.ReadInt32(data);
                    endError = Marshal.ReadInt32(data, 4);
                    Command(ctx, "quit");
                }
                else if (id == LibMpv.EventPropertyChange && ReadDouble(data) is { } property)
                {
                    if (property.Name == "time-pos") position = property.Value;
                    else if (property.Name == "duration" && request.Duration is null) total = property.Value - request.Start;
                    if (total > 0) progress?.Report(Math.Clamp((position - request.Start) / total, 0, 1));
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (endReason == LibMpv.EndFileReasonError)
                throw new InvalidOperationException($"바꾸지 못했어요 ({LibMpv.ErrorString(endError ?? 0)})");
            if (!File.Exists(request.Output) || new FileInfo(request.Output).Length == 0)
                throw new InvalidOperationException("바꾸지 못했어요. 영상이 없는 파일일 수 있어요");
            progress?.Report(1);
            completed = true;
        }
        finally
        {
            LibMpv.mpv_terminate_destroy(ctx);
            if (!completed) File.Delete(request.Output);
        }
    }

    private static IEnumerable<(string, string)> Options(EncodeRequest request)
    {
        yield return ("config", "no");
        yield return ("terminal", "no");
        yield return ("load-scripts", "no");
        yield return ("ytdl", "no");
        yield return ("sid", "no");
        yield return ("audio-display", "no");
        yield return ("o", request.Output);
        if (request.Start > 0) yield return ("start", Format(request.Start));
        if (request.Duration is { } length) yield return ("length", Format(length));

        switch (request.Format)
        {
            case EncodeFormat.Gif:
                yield return ("aid", "no");
                yield return ("of", "gif");
                yield return ("ovc", "gif");
                // 장면 전체에서 고른 256색 팔레트를 쓰면 기본 팔레트보다 훨씬 깨끗하다.
                var width = request.Width ?? GifMaxWidth;
                var scale = width > 0 ? $"scale=w='min({width},iw)':h=-2:flags=lanczos," : "";
                yield return ("vf", Lavfi(
                    $"fps={request.Fps ?? GifFps},{scale}split[a][b];" +
                    "[a]palettegen=stats_mode=diff[p];[b][p]paletteuse=dither=bayer:bayer_scale=4"));
                break;
            case EncodeFormat.Mp4:
                yield return ("of", "mp4");
                yield return ("ofopts", "movflags=+faststart");
                yield return ("ovc", "libx264");
                yield return ("ovcopts", "preset=medium,crf=20");
                yield return ("oac", "aac");
                // H.264(yuv420p)는 가로세로가 짝수여야 한다.
                yield return ("vf", Lavfi("scale=trunc(iw/2)*2:trunc(ih/2)*2,format=yuv420p"));
                break;
        }
    }

    // 필터 그래프에 쉼표와 대괄호가 섞여 있으므로 mpv의 %길이% 인용으로 감싼다.
    private static string Lavfi(string graph) => $"lavfi=graph=%{Encoding.UTF8.GetByteCount(graph)}%{graph}";

    private static (string Name, double Value)? ReadDouble(IntPtr property)
    {
        var name = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(property));
        var format = Marshal.ReadInt32(property, IntPtr.Size);
        var value = Marshal.ReadIntPtr(property, IntPtr.Size * 2);
        if (name is null || format != LibMpv.FormatDouble || value == IntPtr.Zero) return null;
        return (name, BitConverter.Int64BitsToDouble(Marshal.ReadInt64(value)));
    }

    private static void SetOption(IntPtr ctx, string name, string value)
    {
        var code = LibMpv.mpv_set_option_string(ctx, name, value);
        if (code < 0) throw new InvalidOperationException($"{name}: {LibMpv.ErrorString(code)}");
    }

    private static void Command(IntPtr ctx, params string[] args)
    {
        var ptrs = new IntPtr[args.Length + 1];
        try
        {
            for (var i = 0; i < args.Length; i++) ptrs[i] = Marshal.StringToCoTaskMemUTF8(args[i]);
            LibMpv.mpv_command_async(ctx, 0, ptrs);
        }
        finally
        {
            foreach (var p in ptrs)
                if (p != IntPtr.Zero) Marshal.FreeCoTaskMem(p);
        }
    }

    private static string Format(double value) => value.ToString(CultureInfo.InvariantCulture);
}
