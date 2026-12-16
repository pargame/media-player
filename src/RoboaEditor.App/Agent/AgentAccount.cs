using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Anthropic;

namespace RoboaEditor.App.Agent;

/// <summary>로그인하지 못했을 때 사용자에게 그대로 보여 줄 까닭.</summary>
internal sealed class SignInException(string message) : Exception(message);

/// <summary>
/// 앱 안 AI 채팅의 회사 로그인. 브라우저에서 회사 구글 계정으로 로그인하면 회사 서버가 이 PC의 앱(127.0.0.1)으로 한 번 쓰는 코드를 돌려주고,
/// 앱은 그것을 출입증으로 바꿔 둔다. Claude 요청은 이 출입증으로 회사 서버에 보내고, Claude API 키는 서버에만 있다.
/// </summary>
internal static class AgentAccount
{
    private static readonly TimeSpan SignInTimeout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);
    // 다른 프로그램이 같은 사용자로 DPAPI를 풀어도 이 앱이 넣은 값인지 가리게 섞는 값.
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes(AppInfo.Name + ".AgentToken");
    private static readonly HttpClient Http = new() { Timeout = RequestTimeout };

    internal sealed record Session([property: JsonPropertyName("token")] string Token, [property: JsonPropertyName("email")] string Email);

    public sealed record Usage([property: JsonPropertyName("questions")] int Questions, [property: JsonPropertyName("limit")] int Limit);

    /// <summary>회사 서버의 주소(Directory.Build.props의 AgentService).</summary>
    private static string Service { get; } = typeof(AgentAccount).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "AgentService").Value!.TrimEnd('/');

    /// <summary>로그인하거나 로그아웃했을 때. 열려 있는 채팅 창들이 함께 바뀐다.</summary>
    public static event Action? Changed;

    /// <summary>출입증. 로그인하지 않았거나 풀지 못하면 null.</summary>
    private static string? Token
    {
        get
        {
            if (Settings.Current.AgentToken is not { Length: > 0 } sealedToken) return null;
            try
            {
                return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(sealedToken), Entropy, DataProtectionScope.CurrentUser));
            }
            catch (Exception ex) when (ex is CryptographicException or FormatException)
            {
                return null;
            }
        }
    }

    public static bool IsSignedIn => Token is not null;

    public static string? Email => Settings.Current.AgentEmail;

    // 출입증을 직접 넣으면 SDK가 이 PC의 다른 Claude 자격 증명(환경 변수 등)을 찾지 않으므로, 그것이 회사 서버로 새지 않는다.
    public static AnthropicClient CreateClient() => new() { BaseUrl = Service, AuthToken = Token ?? "" };

    /// <summary>브라우저를 열어 로그인을 마칠 때까지 기다린다. 안 되면 SignInException, 그만두면 OperationCanceledException.</summary>
    public static async Task SignInAsync(CancellationToken token)
    {
        var session = await RequestSessionAsync(Service, url => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(), token);
        Settings.Current.AgentToken = Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(session.Token), Entropy, DataProtectionScope.CurrentUser));
        Settings.Current.AgentEmail = session.Email;
        var saved = Settings.Current.Save();
        Changed?.Invoke();
        if (!saved) throw new SignInException("로그인했지만 저장하지 못했어요. 앱을 다시 켜면 또 로그인해야 해요.");
    }

    /// <summary>이 PC에서 로그인을 지우고, 서버의 출입증도 없앤다.</summary>
    public static async Task SignOutAsync()
    {
        var token = Token;
        Forget();
        if (token is null) return;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, Service + "/logout") { Headers = { Authorization = new("Bearer", token) } };
            using var response = await Http.SendAsync(request);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            // 서버에 닿지 못해도 이 PC에서는 이미 지웠고, 서버의 출입증은 쓰지 않으면 저절로 끝난다.
        }
    }

    /// <summary>서버가 출입증을 받지 않을 때 이 PC에 남은 것을 지운다.</summary>
    public static void Forget()
    {
        Settings.Current.AgentToken = null;
        Settings.Current.AgentEmail = null;
        Settings.Current.Save();
        Changed?.Invoke();
    }

    /// <summary>오늘 물은 횟수와 하루 한도. 알아내지 못하면 null.</summary>
    public static async Task<Usage?> ReadUsageAsync()
    {
        if (Token is not { } token) return null;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, Service + "/me") { Headers = { Authorization = new("Bearer", token) } };
            using var response = await Http.SendAsync(request);
            return response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<Usage>() : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return null;
        }
    }

    internal static async Task<Session> RequestSessionAsync(string service, Action<string> openBrowser, CancellationToken token)
    {
        var state = RandomText();
        var verifier = RandomText();
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        try
        {
            openBrowser($"{service}/login?port={port}&state={state}&challenge={challenge}");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            throw new SignInException("브라우저를 열지 못했어요. 기본 브라우저를 확인해 주세요.");
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(SignInTimeout);
        string code;
        try
        {
            code = await WaitForCodeAsync(listener, state, limit.Token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new SignInException("로그인을 기다리다 멈췄어요. 다시 눌러 주세요.");
        }

        try
        {
            using var response = await Http.PostAsJsonAsync(service + "/token", new { code, verifier }, token);
            if (response.IsSuccessStatusCode && await response.Content.ReadFromJsonAsync<Session>(token) is { Token.Length: > 0 } session) return session;
            throw new SignInException(await ReadErrorAsync(response, token) ?? "로그인을 마치지 못했어요. 다시 해 주세요.");
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException || (ex is TaskCanceledException && !token.IsCancellationRequested))
        {
            throw new SignInException("회사 서버에 닿지 못했어요. 인터넷 연결을 확인해 주세요.");
        }
    }

    // 브라우저가 미리 열어 두는 빈 연결이나 아이콘 요청이 섞여 오므로, 연결마다 따로 받으며 우리가 보낸 state를 들고 온 것을 기다린다.
    private static async Task<string> WaitForCodeAsync(TcpListener listener, string state, CancellationToken token)
    {
        var found = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stop = token.Register(() => found.TrySetCanceled(token));
        _ = Task.Run(async () =>
        {
            try
            {
                while (!found.Task.IsCompleted) _ = AnswerAsync(await listener.AcceptTcpClientAsync(token), state, found, token);
            }
            catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException or InvalidOperationException)
            {
                // 기다리기를 마쳤다.
            }
        }, CancellationToken.None);
        return await found.Task;
    }

    private static async Task AnswerAsync(TcpClient client, string state, TaskCompletionSource<string> found, CancellationToken token)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, false, 4096, leaveOpen: true);
                var code = ReadCode(await reader.ReadLineAsync(token), state);
                while (await reader.ReadLineAsync(token) is { Length: > 0 }) { }
                var body = Encoding.UTF8.GetBytes(code is null ? "" : DonePage);
                var head = $"HTTP/1.1 {(code is null ? "404 Not Found" : "200 OK")}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(head), token);
                await stream.WriteAsync(body, token);
                if (code is not null) found.TrySetResult(code);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException)
            {
                // 이 연결만 버린다.
            }
        }
    }

    /// <summary>브라우저가 보낸 요청 첫 줄(GET /?code=…&amp;state=… HTTP/1.1)에서 코드를 꺼낸다. 우리가 시작한 로그인이 아니면 null.</summary>
    internal static string? ReadCode(string? requestLine, string state)
    {
        if (requestLine?.Split(' ') is not ["GET", var target, ..] || target.IndexOf('?') is not (>= 0 and var at)) return null;
        var values = target[(at + 1)..].Split('&').Select(pair => pair.Split('=', 2)).Where(pair => pair.Length == 2)
            .GroupBy(pair => pair[0]).ToDictionary(g => g.Key, g => Uri.UnescapeDataString(g.First()[1]));
        return values.GetValueOrDefault("state") == state && values.GetValueOrDefault("code") is { Length: > 0 } code ? code : null;
    }

    private static async Task<string?> ReadErrorAsync(HttpResponseMessage response, CancellationToken token)
    {
        try
        {
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
            return body.RootElement.GetProperty("error").GetProperty("message").GetString();
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    private static string RandomText() => Base64Url(RandomNumberGenerator.GetBytes(32));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private const string DonePage =
        "<!doctype html><html lang=\"ko\"><meta charset=\"utf-8\"><title>로보아 에디터</title>" +
        "<style>body{font-family:'Malgun Gothic',sans-serif;display:grid;place-items:center;height:90vh;margin:0;color-scheme:light dark}div{text-align:center}p{opacity:.7}</style>" +
        "<div><h2>로그인했어요</h2><p>이 창을 닫고 로보아 에디터로 돌아가 주세요.</p></div>" +
        "<script>history.replaceState(null,'','/')</script></html>";
}
