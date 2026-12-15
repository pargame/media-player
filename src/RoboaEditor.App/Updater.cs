using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace RoboaEditor.App;

/// <summary>
/// GitHub 릴리스로 스스로 업데이트한다. 켤 때(설정에서 껐으면 사용자가 시킬 때만) 최신 릴리스를 확인해서 새 버전이 있으면 받아 두고,
/// 숨은 PowerShell을 띄워 이 프로세스가 끝난 뒤 바꿔 끼운 다음 새 버전을 다시 연다.
/// 설치본(설치 폴더가 Uninstall 레지스트리의 InstallLocation과 같은 경우)은 zip을 받아 새 버전의 install.ps1로 덮어쓰고,
/// 실행 파일 하나짜리는 exe를 받아 그 자리에 바꿔 놓는다. zip을 풀어 그 자리에서 쓰는 앱과 개발 빌드는 건드리지 않는다.
/// </summary>
internal static class Updater
{
    // 켤 때 새 버전을 확인하는 데 기다리는 시간. 인터넷이 느리거나 끊겨도 앱은 이만큼만 늦게 열린다.
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(3);

    private static string AppName => AppInfo.Name;
    private static string? Repository { get; } = Assembly.GetEntryAssembly()?
        .GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "UpdateRepository")?.Value;

    private static string Root { get; } = Path.Combine(AppInfo.DataFolder, "Updates");

    private enum Kind { None, Installed, SingleFile }

    public enum Check
    {
        /// <summary>새 버전이 있다.</summary>
        Available,
        UpToDate,
        /// <summary>인터넷이 끊겼거나 느려서, 또는 릴리스에 받을 파일이 없어서 알아내지 못했다.</summary>
        Unreachable,
        /// <summary>zip을 풀어 그 자리에서 쓰는 앱이나 개발 빌드라서 업데이트하지 않는다.</summary>
        Unsupported,
        /// <summary>같은 앱이 또 켜져 있다. 그 창을 닫아야 바꿀 수 있다.</summary>
        OtherWindowOpen,
    }

    public sealed record Release(Version Version, string Url, string Sha256, bool SingleFile);

    public static bool IsSupported => Mode != Kind.None;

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

    /// <summary>같은 앱의 다른 프로세스가 끝나기를 길어야 timeout만큼 기다린다.</summary>
    public static async Task WaitForOtherProcessesAsync(TimeSpan timeout)
    {
        var name = Path.GetFileNameWithoutExtension(Environment.ProcessPath!);
        var until = DateTime.UtcNow + timeout;
        while (Process.GetProcessesByName(name).Length > 1 && DateTime.UtcNow < until) await Task.Delay(100);
    }

    /// <summary>최신 릴리스를 확인한다. 새 버전이 있을 때만 Release를 함께 돌려준다.</summary>
    public static async Task<(Check Result, Release? Release)> CheckAsync()
    {
        var mode = Mode;
        if (mode == Kind.None) return (Check.Unsupported, null);
        if (Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Environment.ProcessPath!)).Length > 1)
            return (Check.OtherWindowOpen, null);
        try
        {
            Cleanup();
            using var http = CreateClient();
            var latest = await FindLatestAsync(http, mode == Kind.SingleFile);
            if (latest is null) return (Check.Unreachable, null);
            return latest.Version <= AppInfo.Version ? (Check.UpToDate, null) : (Check.Available, latest);
        }
        catch (Exception ex)
        {
            LogError(ex);
            return (Check.Unreachable, null);
        }
    }

    /// <summary>
    /// 새 버전을 받아서 바꿔 끼울 준비를 한다. true면 앱을 바로 끝내야 하고, 끝난 뒤 새 버전이 openPaths를 탭으로 열며 다시 켜진다.
    /// 받지 못했으면 false이고 앱은 지금 버전으로 계속 쓴다.
    /// </summary>
    public static async Task<bool> InstallAsync(Release release, IReadOnlyList<string> openPaths)
    {
        UpdateWindow? window = null;
        try
        {
            window = new UpdateWindow(release.Version);
            window.Show();
            var folder = Path.Combine(Root, release.Version.ToString());
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            Directory.CreateDirectory(folder);
            var download = Path.Combine(folder, "download" + (release.SingleFile ? ".exe" : ".zip"));
            using var http = CreateClient();
            await DownloadAsync(http, release, download, window.SetProgress);

            window.SetPreparing();
            var payload = release.SingleFile ? download : await Task.Run(() => Extract(download, folder));
            StartHelper(release.SingleFile ? Kind.SingleFile : Kind.Installed, payload, folder, openPaths);
            return true;
        }
        catch (Exception ex)
        {
            LogError(ex);
            window?.Close();
            return false;
        }
    }

    private static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Viewer-Updater");
        return http;
    }

    /// <summary>업데이트가 안 되어도 앱은 지금 버전으로 쓴다. 마지막 실패 이유만 남겨 둔다.</summary>
    private static void LogError(Exception error)
    {
        try
        {
            Directory.CreateDirectory(Root);
            File.WriteAllText(Path.Combine(Root, "last-error.txt"), $"{DateTime.Now:s} {error}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>최신 릴리스에서 이 실행 방식이 받을 파일. 확인하지 못했거나 받을 파일이 없으면 null.</summary>
    private static async Task<Release?> FindLatestAsync(HttpClient http, bool singleFile)
    {
        using var timeout = new CancellationTokenSource(CheckTimeout);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repository}/releases/latest");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        string json;
        try
        {
            using var response = await http.SendAsync(request, timeout.Token);
            if (!response.IsSuccessStatusCode) return null;
            json = await response.Content.ReadAsStringAsync(timeout.Token);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            // 오프라인이거나 느리면 조용히 넘어간다.
            return null;
        }

        using var document = JsonDocument.Parse(json);
        var tag = document.RootElement.GetProperty("tag_name").GetString() ?? "";
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var parsed)) return null;
        var extension = singleFile ? ".exe" : ".zip";
        var asset = document.RootElement.GetProperty("assets").EnumerateArray()
            .FirstOrDefault(a => a.GetProperty("name").GetString()?.EndsWith(extension, StringComparison.OrdinalIgnoreCase) == true);
        if (asset.ValueKind != JsonValueKind.Object) return null;
        // 받은 파일은 GitHub가 알려 준 SHA-256과 맞을 때만 쓴다. 체크섬이 없는 릴리스는 받지 않는다.
        if (!asset.TryGetProperty("digest", out var digest) || digest.GetString() is not { } value
            || !value.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) return null;
        return new Release(AppInfo.Normalize(parsed), asset.GetProperty("browser_download_url").GetString()!,
            value["sha256:".Length..], singleFile);
    }

    private static async Task DownloadAsync(HttpClient http, Release release, string path, Action<double?> progress)
    {
        using var response = await http.GetAsync(release.Url, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength;
        await using var source = await response.Content.ReadAsStreamAsync();
        await using (var target = File.Create(path))
        {
            var buffer = new byte[1 << 17];
            long done = 0;
            int read;
            while ((read = await source.ReadAsync(buffer)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read));
                done += read;
                progress(total > 0 ? (double)done / total.Value : null);
            }
        }
        await using var stream = File.OpenRead(path);
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream));
        if (!hash.Equals(release.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("받은 파일의 체크섬이 릴리스와 달라요");
    }

    /// <summary>받은 zip을 풀고 그 안의 앱 폴더(Viewer-…-win-x64\app\처럼 install.ps1과 실행 파일이 같이 있는 곳)를 돌려준다.</summary>
    private static string Extract(string zip, string folder)
    {
        var extracted = Path.Combine(folder, "package");
        ZipFile.ExtractToDirectory(zip, extracted);
        File.Delete(zip);
        return Directory.EnumerateFiles(extracted, "install.ps1", SearchOption.AllDirectories)
                   .Select(Path.GetDirectoryName)
                   .FirstOrDefault(d => d is not null && File.Exists(Path.Combine(d, AppName + ".exe")))
               ?? throw new InvalidDataException("업데이트 zip에 앱 폴더가 없어요");
    }

    private static void StartHelper(Kind mode, string payload, string folder, IReadOnlyList<string> openPaths)
    {
        var script = Path.Combine(folder, "apply.ps1");
        // BOM을 붙여야 Windows PowerShell 5.1이 한글 안내문을 UTF-8로 읽는다.
        File.WriteAllText(script, HelperScript, new UTF8Encoding(true));
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        foreach (var argument in new[]
                 {
                     "-NoProfile", "-ExecutionPolicy", "Bypass", "-WindowStyle", "Hidden", "-STA", "-File", script,
                     "-ProcessId", Environment.ProcessId.ToString(),
                     "-Kind", mode.ToString(),
                     "-Payload", payload,
                     "-Target", mode == Kind.SingleFile ? Environment.ProcessPath! : AppContext.BaseDirectory.TrimEnd('\\'),
                     "-Exe", Environment.ProcessPath!,
                     "-Folder", folder,
                     // 경로에 쓸 수 없는 글자로 이어서 하나의 인자로 넘긴다.
                     "-OpenPath", string.Join('|', openPaths),
                 })
            start.ArgumentList.Add(argument);
        Process.Start(start);
    }

    /// <summary>이미 적용했거나 받다 만 업데이트 폴더를 지운다.</summary>
    private static void Cleanup()
    {
        if (!Directory.Exists(Root)) return;
        foreach (var folder in Directory.EnumerateDirectories(Root))
        {
            try { Directory.Delete(folder, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    // 앱이 끝나기를 기다렸다가 바꿔 끼우고 새 버전을 다시 연다. 새 버전은 처음 켤 때 압축을 푸느라 창이 늦게 뜨므로,
    // 설치하는 동안 띄운 작은 안내 창을 새 버전의 창이 뜰 때까지 그대로 둔다.
    private const string HelperScript = """
        param([int]$ProcessId, [string]$Kind, [string]$Payload, [string]$Target, [string]$Exe, [string]$Folder, [string]$OpenPath)
        $ErrorActionPreference = 'Stop'
        Add-Type -AssemblyName System.Windows.Forms, System.Drawing
        $form = New-Object Windows.Forms.Form
        $form.Text = '로보아 에디터 업데이트'
        $form.FormBorderStyle = 'FixedDialog'; $form.ControlBox = $false; $form.StartPosition = 'CenterScreen'
        $form.ClientSize = New-Object Drawing.Size(380, 112); $form.BackColor = [Drawing.Color]::FromArgb(28, 28, 31)
        $form.TopMost = $true
        $label = New-Object Windows.Forms.Label
        $label.Text = "업데이트를 설치하는 중이에요.`n잠시 뒤 로보아 에디터가 다시 열려요."
        $label.ForeColor = [Drawing.Color]::White; $label.Font = New-Object Drawing.Font('Malgun Gothic', 10)
        $label.Dock = 'Fill'; $label.TextAlign = 'MiddleCenter'
        $bar = New-Object Windows.Forms.ProgressBar
        $bar.Style = 'Marquee'; $bar.MarqueeAnimationSpeed = 25; $bar.Dock = 'Bottom'; $bar.Height = 6
        $form.Controls.Add($label); $form.Controls.Add($bar)
        $form.Show(); [Windows.Forms.Application]::DoEvents()
        try {
            try { Wait-Process -Id $ProcessId -Timeout 120 } catch { }
            if ($Kind -eq 'SingleFile') {
                for ($i = 0; $i -lt 20; $i++) {
                    try { Move-Item -LiteralPath $Payload -Destination $Target -Force; break } catch { Start-Sleep -Milliseconds 500 }
                }
            }
            else {
                & (Join-Path $Payload 'install.ps1') -Source $Payload -Destination $Target | Out-Null
            }
        }
        catch { }
        finally {
            try {
                Set-Location $env:TEMP
                Remove-Item -LiteralPath $Folder -Recurse -Force -ErrorAction SilentlyContinue
                $label.Text = "새 버전을 여는 중이에요.`n처음 켤 때는 조금 걸릴 수 있어요."
                [Windows.Forms.Application]::DoEvents()
                $files = @($OpenPath.Split('|') | Where-Object { $_ } | ForEach-Object { '"' + $_ + '"' })
                $app = if ($files.Count) { Start-Process -FilePath $Exe -ArgumentList $files -PassThru } else { Start-Process -FilePath $Exe -PassThru }
                for ($i = 0; $i -lt 450 -and -not $app.HasExited; $i++) {
                    $app.Refresh()
                    if ($app.MainWindowHandle -ne [IntPtr]::Zero) { break }
                    Start-Sleep -Milliseconds 200; [Windows.Forms.Application]::DoEvents()
                }
            }
            finally { $form.Close() }
        }
        """;
}
