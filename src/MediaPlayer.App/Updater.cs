using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32;

namespace MediaPlayer.App;

/// <summary>
/// GitHub 릴리스로 스스로 업데이트한다. 켤 때 최신 릴리스를 확인해 새 버전을 뒤에서 받아 두고,
/// 앱을 끌 때 숨은 PowerShell을 띄워 이 프로세스가 끝난 뒤 바꿔 끼운다. 그래서 다음에 켜면 새 버전이 열린다.
/// 설치본(설치 폴더가 Uninstall 레지스트리의 InstallLocation과 같은 경우)은 zip을 받아 새 버전의 install.ps1로 덮어쓰고,
/// 실행 파일 하나짜리는 exe를 받아 그 자리에 바꿔 놓는다. zip을 풀어 그 자리에서 쓰는 앱과 개발 빌드는 건드리지 않는다.
/// </summary>
internal static class Updater
{
    private const string ReadyFile = "ready";

    private static string AppName { get; } = Assembly.GetEntryAssembly()?.GetName().Name ?? "MediaPlayer";
    private static Version Current { get; } = Normalize(Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(0, 0));
    private static string? Repository { get; } = Assembly.GetEntryAssembly()?
        .GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "UpdateRepository")?.Value;

    private static string Root { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppName, "Updates");

    private enum Kind { None, Installed, SingleFile }

    private static Kind Mode
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Repository) || Environment.ProcessPath is null) return Kind.None;
            // 실행 파일 하나로 묶인 앱은 처음 실행할 때 임시 폴더에 풀려서, 그 폴더가 실행 파일이 있는 폴더와 다르다.
            if (!SamePath(Path.GetDirectoryName(Environment.ProcessPath)!, AppContext.BaseDirectory)) return Kind.SingleFile;
            using var key = Registry.CurrentUser.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\Uninstall\{AppName}");
            return key?.GetValue("InstallLocation") is string location && SamePath(location, AppContext.BaseDirectory)
                ? Kind.Installed
                : Kind.None;
        }
    }

    /// <summary>새 버전이 있으면 받아 둔다. 받아 둔 버전을 돌려주고, 받을 것이 없거나 실패하면 null이다.</summary>
    public static async Task<Version?> DownloadAsync(CancellationToken cancel = default)
    {
        var mode = Mode;
        if (mode == Kind.None) return null;
        try
        {
            Cleanup();
            if (Pending() is { } pending) return pending.Version;

            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Viewer-Updater");
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            using var release = JsonDocument.Parse(
                await http.GetStringAsync($"https://api.github.com/repos/{Repository}/releases/latest", cancel));
            var tag = release.RootElement.GetProperty("tag_name").GetString() ?? "";
            if (!Version.TryParse(tag.TrimStart('v', 'V'), out var parsed)) return null;
            var latest = Normalize(parsed);
            if (latest <= Current) return null;

            var extension = mode == Kind.SingleFile ? ".exe" : ".zip";
            var asset = release.RootElement.GetProperty("assets").EnumerateArray()
                .FirstOrDefault(a => a.GetProperty("name").GetString()?.EndsWith(extension, StringComparison.OrdinalIgnoreCase) == true);
            if (asset.ValueKind != JsonValueKind.Object) return null;
            // 받은 파일은 GitHub가 알려 준 SHA-256과 맞을 때만 쓴다. 체크섬이 없는 릴리스는 받지 않는다.
            if (!asset.TryGetProperty("digest", out var digestElement) || digestElement.GetString() is not { } digest
                || !digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) return null;
            var url = asset.GetProperty("browser_download_url").GetString()!;

            var folder = Path.Combine(Root, latest.ToString());
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            Directory.CreateDirectory(folder);
            var download = Path.Combine(folder, "download" + extension);
            using (var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancel))
            {
                response.EnsureSuccessStatusCode();
                await using var source = await response.Content.ReadAsStreamAsync(cancel);
                await using var target = File.Create(download);
                await source.CopyToAsync(target, cancel);
            }
            string hash;
            await using (var stream = File.OpenRead(download))
                hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancel));
            if (!hash.Equals(digest["sha256:".Length..], StringComparison.OrdinalIgnoreCase))
            {
                Directory.Delete(folder, true);
                return null;
            }

            string payload;
            if (mode == Kind.SingleFile) payload = download;
            else
            {
                var extracted = Path.Combine(folder, "package");
                ZipFile.ExtractToDirectory(download, extracted);
                File.Delete(download);
                // zip 안은 Viewer-<버전>-win-x64\app\ 이다. 설치 스크립트가 들어 있는 앱 폴더를 찾는다.
                payload = Directory.EnumerateFiles(extracted, "install.ps1", SearchOption.AllDirectories)
                    .Select(Path.GetDirectoryName).FirstOrDefault(d => d is not null && File.Exists(Path.Combine(d, AppName + ".exe")))
                    ?? throw new InvalidDataException("업데이트 zip에 앱 폴더가 없어요");
            }
            File.WriteAllText(Path.Combine(folder, ReadyFile), payload);
            return latest;
        }
        catch (Exception ex)
        {
            // 업데이트는 뒤에서 조용히 도는 일이라 실패해도 앱을 멈추지 않는다. 마지막 실패 이유만 남겨 둔다.
            try
            {
                Directory.CreateDirectory(Root);
                File.WriteAllText(Path.Combine(Root, "last-error.txt"), $"{DateTime.Now:s} {ex}");
            }
            catch (Exception ex2) when (ex2 is IOException or UnauthorizedAccessException) { }
            return null;
        }
    }

    /// <summary>받아 둔 새 버전이 있으면, 이 프로세스가 끝난 뒤 바꿔 끼우는 숨은 PowerShell을 띄운다. 앱을 끌 때 부른다.</summary>
    public static void ApplyOnExit()
    {
        var mode = Mode;
        if (mode == Kind.None || Pending() is not { } pending) return;
        // 같은 앱이 더 켜져 있으면 파일을 쓰고 있으므로 다음에 끌 때 바꾼다.
        if (Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Environment.ProcessPath!)).Length > 1) return;

        var script = Path.Combine(pending.Folder, "apply.ps1");
        File.WriteAllText(script, mode == Kind.SingleFile ? SingleFileScript : InstalledScript);
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        foreach (var argument in new[]
                 {
                     "-NoProfile", "-ExecutionPolicy", "Bypass", "-WindowStyle", "Hidden", "-File", script,
                     "-ProcessId", Environment.ProcessId.ToString(), "-Payload", pending.Payload,
                     "-Target", mode == Kind.SingleFile ? Environment.ProcessPath! : AppContext.BaseDirectory.TrimEnd('\\'),
                     "-Folder", pending.Folder,
                 })
            start.ArgumentList.Add(argument);
        try { Process.Start(start); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    private static (Version Version, string Folder, string Payload)? Pending()
    {
        if (!Directory.Exists(Root)) return null;
        foreach (var folder in Directory.EnumerateDirectories(Root))
        {
            if (!Version.TryParse(Path.GetFileName(folder), out var version) || Normalize(version) <= Current) continue;
            var ready = Path.Combine(folder, ReadyFile);
            if (!File.Exists(ready)) continue;
            var payload = File.ReadAllText(ready).Trim();
            if (File.Exists(payload) || Directory.Exists(payload)) return (Normalize(version), folder, payload);
        }
        return null;
    }

    /// <summary>이미 적용했거나 받다 만 옛 버전 폴더를 지운다.</summary>
    private static void Cleanup()
    {
        if (!Directory.Exists(Root)) return;
        foreach (var folder in Directory.EnumerateDirectories(Root))
        {
            var done = !Version.TryParse(Path.GetFileName(folder), out var version) || Normalize(version) <= Current
                       || !File.Exists(Path.Combine(folder, ReadyFile));
            if (!done) continue;
            try { Directory.Delete(folder, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    // Windows PowerShell 5.1은 BOM 없는 스크립트를 ANSI로 읽으므로 스크립트 본문은 ASCII만 쓴다. 경로는 인자로 받는다.
    private const string WaitForExit = """
        param([int]$ProcessId, [string]$Payload, [string]$Target, [string]$Folder)
        $ErrorActionPreference = 'Stop'
        try { Wait-Process -Id $ProcessId -Timeout 120 } catch { }
        if (Get-Process -Id $ProcessId -ErrorAction SilentlyContinue) { exit 1 }

        """;

    private const string SingleFileScript = WaitForExit + """
        for ($i = 0; $i -lt 20; $i++) {
            try { Move-Item -LiteralPath $Payload -Destination $Target -Force; break } catch { Start-Sleep -Milliseconds 500 }
        }
        if (-not (Test-Path -LiteralPath $Payload)) { Remove-Item -LiteralPath $Folder -Recurse -Force -ErrorAction SilentlyContinue }
        """;

    private const string InstalledScript = WaitForExit + """
        & (Join-Path $Payload 'install.ps1') -Source $Payload -Destination $Target | Out-Null
        Set-Location $env:TEMP
        Remove-Item -LiteralPath $Folder -Recurse -Force -ErrorAction SilentlyContinue
        """;
}
