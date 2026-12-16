using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;

namespace RoboaEditor.App;

/// <summary>
/// 앱을 하나만 띄워 두기 위한 것. 먼저 켜진 앱이 이름 붙은 파이프를 쥐고, 나중에 켜진 앱은 열 파일을 그 파이프로 넘기고 끝난다.
/// 켜지는 데 오래 걸려 여러 번 더블클릭해도 창이 여러 개 뜨지 않고, 넘겨받은 파일은 먼저 켜진 앱이 탭으로 연다.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(5);

    private readonly NamedPipeServerStream _pipe;
    private readonly CancellationTokenSource _stop = new();

    // 이 환경 변수에 이름을 적어 켜면 그 이름끼리만 만난다. 깔아 둔 앱을 쓰는 중에도 개발 빌드를 따로 띄워 시험할 수 있다.
    private const string InstanceVariable = "ROBOA_EDITOR_INSTANCE";

    /// <summary>같은 사용자가 같은 로그인 세션에서 켠 앱끼리만 만나도록 지은 파이프 이름.</summary>
    public static string DefaultName { get; } =
        $"{AppInfo.Name}.{Environment.UserName}.{Process.GetCurrentProcess().SessionId}"
        + (Environment.GetEnvironmentVariable(InstanceVariable) is { Length: > 0 } instance ? $".{instance}" : "");

    /// <summary>
    /// AI 연동이 백그라운드에 켠 앱의 이름. 사람이 켠 앱과 달라야, 사람이 연 파일이 보이지 않는 앱으로 넘어가지 않는다.
    /// </summary>
    public static string BackgroundName { get; } = DefaultName + ".background";

    private SingleInstance(NamedPipeServerStream pipe) => _pipe = pipe;

    /// <summary>먼저 켜진 앱이 없으면 자리를 차지하고 돌려준다. 이미 있으면 null.</summary>
    public static SingleInstance? Claim(string name)
    {
        try
        {
            // 파이프를 하나만 만들 수 있게 해 두면, 누가 이미 쥐고 있을 때 만들기가 실패한다.
            return new SingleInstance(new NamedPipeServerStream(name, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>넘어오는 요청을 받기 시작한다. received는 받을 때마다 다른 스레드에서 불린다(파일이 없으면 빈 목록).</summary>
    public void Listen(Action<IReadOnlyList<string>> received) => _ = Task.Run(() => ListenAsync(received));

    private async Task ListenAsync(Action<IReadOnlyList<string>> received)
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await _pipe.WaitForConnectionAsync(_stop.Token);
                string text;
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token))
                {
                    timeout.CancelAfter(ReadTimeout);
                    using var reader = new StreamReader(_pipe, Encoding.UTF8, false, 4096, leaveOpen: true);
                    text = await reader.ReadToEndAsync(timeout.Token);
                }
                _pipe.Disconnect();
                received(text.Split('\n', StringSplitOptions.RemoveEmptyEntries));
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
            {
                if (_stop.IsCancellationRequested) return;
                // 보내던 쪽이 중간에 끊겼다. 다음 요청을 받을 수 있게 연결만 정리한다.
                try { if (_pipe.IsConnected) _pipe.Disconnect(); }
                catch (Exception inner) when (inner is IOException or InvalidOperationException or ObjectDisposedException) { return; }
            }
        }
    }

    /// <summary>먼저 켜진 앱에 열 파일을 넘긴다. 넘기지 못했으면(그 앱이 멈췄거나 끝나는 중) false.</summary>
    public static bool Send(string name, IReadOnlyList<string> paths)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", name, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(ConnectTimeout);
            // 사용자가 방금 켠 이 프로세스만 창을 앞으로 올릴 수 있으므로, 받는 쪽이 올릴 수 있게 허락해 둔다.
            NativeMethods.AllowSetForegroundWindow(NativeMethods.AnyProcess);
            var bytes = Encoding.UTF8.GetBytes(string.Join('\n', paths));
            pipe.Write(bytes, 0, bytes.Length);
            // 받는 쪽이 다 읽을 때까지 연결을 쥐고 있는다. 먼저 끊으면, 받는 쪽이 아직 기다리기 시작하지 않았을 때 보낸 것이 버려진다.
            try
            {
                Task.Run(pipe.WaitForPipeDrain).Wait(ConnectTimeout);
            }
            catch (AggregateException)
            {
                // 다 읽고 먼저 끊은 것이다. 보낸 것은 이미 넘어갔다.
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _pipe.Dispose();
    }
}
