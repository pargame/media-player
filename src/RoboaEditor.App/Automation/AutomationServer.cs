using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;

namespace RoboaEditor.App.Automation;

/// <summary>
/// 켜져 있는 앱이 AI 연동 요청을 받는 이름 붙은 파이프. 같은 사용자·같은 로그인 세션의 프로세스만 붙을 수 있다.
/// 한 줄에 요청 하나({"tool": 이름, "args": {...}})를 받아 한 줄로 결과({"text", "images", "isError"})를 돌려준다.
/// MCP 서버(RoboaEditor.exe --mcp)가 이 파이프로 앱을 다룬다.
/// </summary>
internal static class AutomationServer
{
    // 앱 하나만 켜 두는 파이프 이름 뒤에 붙여, 같은 앱끼리만 만나게 한다.
    private const string Suffix = ".ai";
    private static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan IdleCheck = TimeSpan.FromSeconds(5);

    /// <summary>사람이 켠 앱의 파이프.</summary>
    public static string UserPipe => SingleInstance.DefaultName + Suffix;

    /// <summary>AI 연동이 백그라운드에 켠 앱의 파이프.</summary>
    public static string BackgroundPipe => SingleInstance.BackgroundName + Suffix;

    private static readonly CancellationTokenSource Stop = new();
    private static int _connections;

    public static void Start()
    {
        _ = Task.Run(AcceptAsync);
        if (AutomationTools.LaunchedForAutomation) _ = Task.Run(ExitWhenUnusedAsync);
    }

    public static void Shutdown() => Stop.Cancel();

    /// <summary>
    /// 백그라운드 앱은 사람이 보고 닫을 수 없으므로, 붙어 있는 AI 도구가 없으면 잠시 뒤 스스로 끝난다.
    /// 저장하지 않은 내용이 있거나 하던 일이 있으면 남겨 두어 다음에 붙는 AI 도구가 이어서 하게 한다.
    /// </summary>
    private static async Task ExitWhenUnusedAsync()
    {
        var used = DateTime.UtcNow;
        while (!Stop.IsCancellationRequested)
        {
            await Task.Delay(IdleCheck);
            if (Volatile.Read(ref _connections) > 0) used = DateTime.UtcNow;
            if (DateTime.UtcNow - used < IdleLimit || Application.Current is not { } app) continue;
            await app.Dispatcher.InvokeAsync(() =>
            {
                if (!MainWindow.HasUnsavedChanges && !MainWindow.IsAnyWorking && Volatile.Read(ref _connections) == 0) app.Shutdown();
            });
        }
    }

    private static async Task AcceptAsync()
    {
        var name = AutomationTools.LaunchedForAutomation ? BackgroundPipe : UserPipe;
        while (!Stop.IsCancellationRequested)
        {
            NamedPipeServerStream pipe;
            try
            {
                pipe = new NamedPipeServerStream(name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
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
            Interlocked.Increment(ref _connections);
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
            finally
            {
                Interlocked.Decrement(ref _connections);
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
