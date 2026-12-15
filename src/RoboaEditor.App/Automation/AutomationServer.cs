using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace RoboaEditor.App.Automation;

/// <summary>
/// 켜져 있는 앱이 AI 연동 요청을 받는 이름 붙은 파이프. 같은 사용자·같은 로그인 세션의 프로세스만 붙을 수 있다.
/// 한 줄에 요청 하나({"tool": 이름, "args": {...}})를 받아 한 줄로 결과({"text", "images", "isError"})를 돌려준다.
/// MCP 서버(RoboaEditor.exe --mcp)가 이 파이프로 앱을 다룬다.
/// </summary>
internal static class AutomationServer
{
    /// <summary>앱 하나만 켜 두는 파이프 이름 뒤에 붙여, 같은 앱끼리만 만나게 한다.</summary>
    public static string PipeName => SingleInstance.DefaultName + ".ai";

    private static readonly CancellationTokenSource Stop = new();

    public static void Start() => _ = Task.Run(AcceptAsync);

    public static void Shutdown() => Stop.Cancel();

    private static async Task AcceptAsync()
    {
        while (!Stop.IsCancellationRequested)
        {
            NamedPipeServerStream pipe;
            try
            {
                pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(Stop.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (IOException)
            {
                await Task.Delay(1000);
                continue;
            }
            _ = Task.Run(() => ServeAsync(pipe));
        }
    }

    private static async Task ServeAsync(NamedPipeServerStream pipe)
    {
        await using (pipe)
        {
            using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 1 << 16, leaveOpen: true);
            await using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 1 << 16, leaveOpen: true) { AutoFlush = true };
            try
            {
                while (await reader.ReadLineAsync(Stop.Token) is { } line)
                {
                    var result = Handle(line);
                    var reply = new JsonObject
                    {
                        ["text"] = result.Text,
                        ["images"] = new JsonArray(result.Images.Select(i => (JsonNode)i).ToArray()),
                        ["isError"] = result.IsError,
                    };
                    await writer.WriteLineAsync(reply.ToJsonString());
                }
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
            {
                // 연결한 쪽이 끊었거나 앱이 끝나는 중이다.
            }
        }
    }

    private static AutomationResult Handle(string line)
    {
        try
        {
            using var request = JsonDocument.Parse(line);
            var root = request.RootElement;
            var tool = root.GetProperty("tool").GetString() ?? "";
            var args = root.TryGetProperty("args", out var value) ? value.Clone() : default;
            return AutomationTools.Execute(tool, args);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return AutomationResult.Fail($"요청을 읽지 못했어요: {ex.Message}");
        }
    }
}
