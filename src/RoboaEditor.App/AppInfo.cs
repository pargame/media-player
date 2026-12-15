using System.IO;
using System.Reflection;

namespace RoboaEditor.App;

/// <summary>이 앱의 이름·버전과, 사용자별로 남기는 파일을 두는 폴더.</summary>
internal static class AppInfo
{
    // 실행 파일 이름이 아니라 어셈블리 이름을 써서, 설치본과 이름을 바꾼 휴대용 실행 파일이 같은 폴더를 쓴다.
    public static string Name { get; } = Assembly.GetEntryAssembly()?.GetName().Name ?? "RoboaEditor";

    public static Version Version { get; } = Normalize(Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(0, 0));

    public static string DataFolder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Name);

    // 예전 이름(어셈블리 이름). 설정·도장 목록은 그 이름의 폴더에 있었다.
    private static readonly string[] LegacyNames = ["RoboaViewer"];

    /// <summary>
    /// 이름을 바꾼 뒤 처음 켤 때, 예전 이름의 데이터 폴더(설정, 도장 목록, 받아 둔 도구)를 새 이름으로 옮긴다.
    /// 통째로 옮기지 못하면(다른 프로세스가 붙잡고 있으면) 설정 파일만 복사한다.
    /// </summary>
    public static void MoveLegacyData()
    {
        if (Directory.Exists(DataFolder)) return;
        var appData = Path.GetDirectoryName(DataFolder)!;
        foreach (var legacy in LegacyNames.Select(name => Path.Combine(appData, name)).Where(Directory.Exists))
        {
            if (string.Equals(legacy, DataFolder, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                Directory.Move(legacy, DataFolder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                try
                {
                    Directory.CreateDirectory(DataFolder);
                    var settings = Path.Combine(legacy, "settings.json");
                    if (File.Exists(settings)) File.Copy(settings, Path.Combine(DataFolder, "settings.json"));
                }
                catch (Exception copy) when (copy is IOException or UnauthorizedAccessException)
                {
                }
            }
            return;
        }
    }

    /// <summary>1.5와 1.5.0.0을 같은 버전으로 견주도록 세 자리로 맞춘다.</summary>
    public static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));
}
