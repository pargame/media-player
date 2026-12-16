using System.Security.Cryptography;
using System.Text;
using Anthropic;

namespace RoboaEditor.App.Agent;

/// <summary>
/// 앱 안 AI 채팅이 쓰는 Claude API 키. 설정 파일에 두되, 이 Windows 사용자만 풀 수 있게 DPAPI로 암호화해 둔다.
/// 앱에 넣은 키가 없으면 SDK가 스스로 찾는 자격 증명(ANTHROPIC_API_KEY 환경 변수, ant auth login)을 쓴다.
/// </summary>
internal static class AgentKey
{
    private const string EnvironmentKey = "ANTHROPIC_API_KEY";
    // 다른 프로그램이 같은 사용자로 DPAPI를 풀어도 이 앱이 넣은 값인지 가리게 섞는 값.
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes(AppInfo.Name + ".AgentKey");

    /// <summary>앱에 넣은 키. 없거나 풀지 못하면 null.</summary>
    public static string? Stored
    {
        get
        {
            if (Settings.Current.AgentKey is not { Length: > 0 } sealedKey) return null;
            try
            {
                return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(sealedKey), Entropy, DataProtectionScope.CurrentUser));
            }
            catch (Exception ex) when (ex is CryptographicException or FormatException)
            {
                return null;
            }
        }
    }

    /// <summary>앱에 넣은 키나 환경 변수의 키가 있으면 true. 없으면 채팅 창이 키를 먼저 묻는다.</summary>
    public static bool IsConfigured => Stored is not null || Environment.GetEnvironmentVariable(EnvironmentKey) is { Length: > 0 };

    /// <summary>앱에 넣은 키가 아니라 환경 변수로 연결되어 있는지. 이때는 앱에서 연결을 끊을 수 없다.</summary>
    public static bool FromEnvironment => Stored is null && Environment.GetEnvironmentVariable(EnvironmentKey) is { Length: > 0 };

    public static bool Save(string key)
    {
        Settings.Current.AgentKey = Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(key.Trim()), Entropy, DataProtectionScope.CurrentUser));
        return Settings.Current.Save();
    }

    public static void Forget()
    {
        Settings.Current.AgentKey = null;
        Settings.Current.Save();
    }

    /// <summary>키를 넣은 클라이언트. key를 주면 그 키로(넣기 전에 맞는지 볼 때), 아니면 저장한 키나 SDK 기본 자격 증명으로 만든다.</summary>
    public static AnthropicClient CreateClient(string? key = null) =>
        (key ?? Stored) is { } chosen ? new AnthropicClient { ApiKey = chosen } : new AnthropicClient();
}
