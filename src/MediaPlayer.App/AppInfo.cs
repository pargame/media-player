using System.IO;
using System.Reflection;

namespace MediaPlayer.App;

/// <summary>이 앱의 이름·버전과, 사용자별로 남기는 파일을 두는 폴더.</summary>
internal static class AppInfo
{
    // 실행 파일 이름이 아니라 어셈블리 이름을 써서, 설치본과 이름을 바꾼 휴대용 실행 파일이 같은 폴더를 쓴다.
    public static string Name { get; } = Assembly.GetEntryAssembly()?.GetName().Name ?? "MediaPlayer";

    public static Version Version { get; } = Normalize(Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(0, 0));

    public static string DataFolder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Name);

    /// <summary>1.5와 1.5.0.0을 같은 버전으로 견주도록 세 자리로 맞춘다.</summary>
    public static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));
}
