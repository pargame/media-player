using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;
using RoboaEditor.App.Agent;
using RoboaEditor.App.Automation;

namespace RoboaEditor.Tests;

// 앱 안 AI 채팅이 Claude에게 주는 도구는, 사용자가 직접 할 저장만 빼고 MCP 서버가 알리는 도구와 같아야 한다.
public static class AgentTests
{
    public static void AI_채팅의_도구는_저장만_빼고_MCP_도구를_그대로_옮긴다()
    {
        var definitions = AutomationTools.Definitions().Select(d => d!.AsObject()).Where(d => d["name"]!.GetValue<string>() is not ("save_document" or "save_image")).ToList();
        var tools = AgentConversation.BuildTools();
        Check.Equal(definitions.Count, tools.Count);
        for (var i = 0; i < tools.Count; i++)
        {
            Check.True(tools[i].TryPickBetaTool(out var tool), $"{i}번째 도구는 사용자 정의 도구");
            var definition = definitions[i];
            Check.Equal(definition["name"]!.GetValue<string>(), tool!.Name);
            Check.Equal(definition["description"]!.GetValue<string>(), tool.Description);
            // 요청에 실리는 모양으로 바꿔 보아, 입력 형식이 object이고 속성이 하나도 빠지지 않았는지 본다.
            using var sent = JsonDocument.Parse(JsonSerializer.Serialize(tool));
            var schema = sent.RootElement.GetProperty("input_schema");
            Check.Equal("object", schema.GetProperty("type").GetString());
            var expected = definition["inputSchema"]!["properties"]!.AsObject().Select(p => p.Key).Order().ToList();
            var actual = schema.TryGetProperty("properties", out var properties) ? properties.EnumerateObject().Select(p => p.Name).Order().ToList() : [];
            Check.Equal(string.Join(",", expected), string.Join(",", actual), $"{tool.Name}의 속성");
        }
    }

    public static void 채팅에서는_저장하는_도구를_불러도_저장하지_않는다()
    {
        AutomationTools.FromChat.Value = true;
        try
        {
            foreach (var tool in new[] { "save_document", "save_image" })
                Check.True(AutomationTools.Execute(tool, default) is { IsError: true } refused && refused.Text.Contains("사용자가 직접"), tool);
        }
        finally
        {
            AutomationTools.FromChat.Value = false;
        }
    }

    public static void 로그인은_우리가_시작한_것만_받는다()
    {
        Check.Equal("abc", AgentAccount.ReadCode("GET /?code=abc&state=s1 HTTP/1.1", "s1"));
        foreach (var line in new[] { null, "", "GET /favicon.ico HTTP/1.1", "GET /?code=abc&state=other HTTP/1.1", "GET /?state=s1 HTTP/1.1", "POST /?code=abc&state=s1 HTTP/1.1" })
            Check.True(AgentAccount.ReadCode(line, "s1") is null, $"받지 않아야 함: {line}");
    }

    // 회사 서버와 브라우저를 흉내 내어, 브라우저를 열고 코드를 받아 출입증으로 바꾸는 데까지 본다.
    public static void 브라우저_로그인을_마치면_출입증을_받는다()
    {
        using var server = new HttpListener();
        var port = Random.Shared.Next(20000, 40000);
        server.Prefixes.Add($"http://localhost:{port}/");
        server.Start();
        var challenge = "";
        var answered = Task.Run(async () =>
        {
            var context = await server.GetContextAsync();
            using var body = await JsonDocument.ParseAsync(context.Request.InputStream);
            var verifier = body.RootElement.GetProperty("verifier").GetString()!;
            var proof = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            var ok = proof == challenge && body.RootElement.GetProperty("code").GetString() == "one-time";
            context.Response.StatusCode = ok ? 200 : 400;
            await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(ok ? """{"token":"pass","email":"kim@test.example"}""" : "{}"));
            context.Response.Close();
        });
        var page = "";
        void Browser(string url) => Task.Run(async () =>
        {
            var query = HttpUtility.ParseQueryString(new Uri(url).Query);
            challenge = query["challenge"]!;
            var back = $"http://127.0.0.1:{query["port"]}/";
            using var http = new HttpClient();
            using (var icon = await http.GetAsync(back + "favicon.ico")) Check.Equal(HttpStatusCode.NotFound, icon.StatusCode);
            page = await http.GetStringAsync($"{back}?code=one-time&state={query["state"]}");
        });
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var session = AgentAccount.RequestSessionAsync($"http://localhost:{port}", Browser, limit.Token).GetAwaiter().GetResult();
        answered.Wait(limit.Token);
        Check.Equal("pass", session.Token);
        Check.Equal("kim@test.example", session.Email);
        SpinWait.SpinUntil(() => page.Length > 0, 5000);
        Check.True(page.Contains("로그인했어요"), "브라우저에 끝났다고 알림");
    }
}
