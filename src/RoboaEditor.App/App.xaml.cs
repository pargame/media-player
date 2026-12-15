using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace RoboaEditor.App;

public partial class App : Application
{
    private static readonly TimeSpan CheckNoticeDelay = TimeSpan.FromMilliseconds(500);

    private SingleInstance? _instance;
    private PluginHost? _plugins;
    // 창이 뜨기 전에 열어 달라고 받은 파일: 이 앱을 켤 때 받은 것과, 업데이트를 확인하고 받는 동안 다른 프로세스가 넘긴 것.
    // 창이 뜨면 열고 null이 된다. 업데이트하게 되면 새 버전이 대신 연다.
    private List<string>? _waiting = [];

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        switch (e.Args.FirstOrDefault())
        {
            case "--register":
                FileAssociations.Register(LoadPlugins());
                Shutdown();
                return;
            case "--unregister":
                FileAssociations.Unregister();
                Shutdown();
                return;
        }

        // 넘겨받는 쪽은 현재 폴더가 다르므로 상대 경로는 여기서 풀어 둔다.
        var paths = e.Args.Select(FullPath).ToList();
        _instance = SingleInstance.Claim(SingleInstance.DefaultName);
        // 먼저 켜진 앱이 있으면 파일을 넘기고 끝낸다. 넘기지 못했으면 따로 켠다.
        if (_instance is null && SingleInstance.Send(SingleInstance.DefaultName, paths))
        {
            Shutdown();
            return;
        }
        _instance?.Listen(received => Dispatcher.BeginInvoke(() => OpenFromOtherProcess(received)));

        AppInfo.MoveLegacyData();
        Themes.EnsureApplied();
        var open = _waiting!;
        open.AddRange(paths);
        // 새 버전은 창을 열기 전에 확인한다. 확인하는 동안 플러그인을 읽어 두어 기다리는 시간을 줄인다.
        // 안내 창만 떠 있다가 닫혀도 앱이 끝나지 않게, 창을 열 때까지는 직접 끝낼 때만 끝나게 한다.
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var update = Settings.Current.AutoUpdate && Updater.IsSupported ? Updater.CheckAsync() : null;
        _plugins = LoadPlugins();
        if (update is not null && await UpdateBeforeStartAsync(update, open))
        {
            Shutdown();
            return;
        }
        ShutdownMode = ShutdownMode.OnLastWindowClose;
        _waiting = null;
        // 안내 창이 먼저 떴으면 그 창이 앱의 주 창으로 잡혀 있으므로 바로잡는다.
        MainWindow = new MainWindow(_plugins, open);
        MainWindow.Show();
        RegisterQuietly(_plugins);
        WebEditorView.Prewarm();
    }

    /// <summary>
    /// 새 버전이 있으면 안내 창만 띄운 채 받아서 바꿔 끼울 준비를 한다. true면 앱을 끝내야 하고, 새 버전이 openPaths를 열며 켜진다.
    /// 새 버전이 없거나 확인하지 못했거나 받지 못했으면 false이고 지금 버전으로 연다.
    /// </summary>
    private static async Task<bool> UpdateBeforeStartAsync(Task<(Updater.Check Result, Updater.Release? Release)> checking, IReadOnlyList<string> openPaths)
    {
        // 확인이 금방 끝나지 않으면 켜지는 중임을 알 수 있게 작은 안내를 띄운다.
        UpdateWindow? notice = null;
        if (await Task.WhenAny(checking, Task.Delay(CheckNoticeDelay)) != checking)
        {
            notice = UpdateWindow.Checking();
            notice.Show();
        }
        var (_, release) = await checking;
        notice?.Close();
        return release is not null && await Updater.InstallAsync(release, openPaths);
    }

    private void OpenFromOtherProcess(IReadOnlyList<string> paths)
    {
        if (_waiting is not null) _waiting.AddRange(paths);
        else RoboaEditor.App.MainWindow.OpenExternal(paths);
    }

    private static string FullPath(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path;
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _instance?.Dispose();
        _plugins?.Dispose();
        base.OnExit(e);
    }

    /// <summary>
    /// 설치하지 않고 받은 실행 파일만 켜도 파일 열기 후보가 되도록, 창을 띄운 뒤 뒤에서 조용히 등록한다.
    /// 개발 빌드나 zip을 풀어 그 자리에서 쓰는 앱은 자리가 정해진 것이 아니므로 등록하지 않는다.
    /// </summary>
    private static void RegisterQuietly(PluginHost plugins)
    {
        if (!Updater.IsSupported) return;
        _ = Task.Run(() =>
        {
            try
            {
                FileAssociations.EnsureRegistered(plugins);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                // 등록하지 못해도 앱을 쓰는 데는 지장이 없다. 다음에 켤 때 다시 해 본다.
            }
        });
    }

    private static PluginHost LoadPlugins() => PluginHost.Load(Path.Combine(AppContext.BaseDirectory, "plugins"));

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(e.Exception.Message, "오류가 났어요", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
