using System.IO;
using System.Reflection;

namespace RoboaEditor.App;

/// <summary>이 앱의 이름·버전과, 사용자별로 남기는 파일을 두는 폴더.</summary>
internal static class AppInfo
{
    // 실행 파일 이름이 아니라 어셈블리 이름을 써서, 받은 실행 파일의 이름을 바꿔도 같은 폴더를 쓴다.
    public static string Name { get; } = Assembly.GetEntryAssembly()?.GetName().Name ?? "RoboaEditor";

    public static Version Version { get; } = Normalize(Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(0, 0));

    /// <summary>릴리스하기 전에 써 보는 알파 판인지. 업데이트를 확인하지 않고, 파일을 여는 기본 앱으로 등록하지도 않는다.</summary>
    public static bool IsAlpha { get; } = Metadata("Channel") == "alpha";

    /// <summary>창 제목과 메뉴에 보이는 버전. 알파는 같은 버전으로 여러 번 만들므로 만든 때를 붙인다.</summary>
    public static string VersionLabel { get; } = IsAlpha ? $"{Version} ({Metadata("BuildStamp")})" : Version.ToString();

    /// <summary>빌드할 때 프로젝트 파일이 어셈블리에 적어 둔 값. 없거나 비었으면 null.</summary>
    public static string? Metadata(string key) =>
        typeof(AppInfo).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == key)?.Value is { Length: > 0 } value ? value : null;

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

    /// <summary>알파를 처음 켤 때, 쓰던 앱의 설정(테마, 로그인 등)과 도장을 베껴 온다. 쓰던 앱의 것은 그대로 둔다.</summary>
    public static void CopyReleaseData()
    {
        var release = Path.Combine(Path.GetDirectoryName(DataFolder)!, "RoboaEditor");
        if (!IsAlpha || Directory.Exists(DataFolder) || !Directory.Exists(release)) return;
        try
        {
            Directory.CreateDirectory(DataFolder);
            foreach (var file in new[] { "settings.json" }.Select(name => Path.Combine(release, name))
                         .Concat(Directory.Exists(Path.Combine(release, "Stamps")) ? Directory.GetFiles(Path.Combine(release, "Stamps")) : []))
            {
                if (!File.Exists(file)) continue;
                var copy = Path.Combine(DataFolder, Path.GetRelativePath(release, file));
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                File.Copy(file, copy);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 베끼지 못하면 처음 쓰는 앱처럼 시작한다.
        }
    }

    /// <summary>1.5와 1.5.0.0을 같은 버전으로 견주도록 세 자리로 맞춘다.</summary>
    public static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));
}
