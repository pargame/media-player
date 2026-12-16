using System.Text.Json;
using RoboaEditor.App.Agent;
using RoboaEditor.App.Automation;

namespace RoboaEditor.Tests;

// 앱 안 AI 채팅이 Claude에게 주는 도구는 MCP 서버가 알리는 도구와 같아야 한다.
public static class AgentTests
{
    public static void AI_채팅의_도구는_MCP_도구를_그대로_옮긴다()
    {
        var definitions = AutomationTools.Definitions().Select(d => d!.AsObject()).ToList();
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
}
