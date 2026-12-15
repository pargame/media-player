using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace RoboaViewer.App;

public partial class App : Application
{
    private SingleInstance? _instance;
    private PluginHost? _plugins;
    // 창이 뜨기 전에(업데이트를 확인하는 동안 등) 다른 프로세스가 넘긴 파일. 창이 뜨면 연다.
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

        Themes.EnsureApplied();
        // 창부터 띄운다. 새 버전 확인은 인터넷이 느리면 몇 초 걸리는데, 그동안 아무것도 안 보이면 켜지는 줄 모른다.
        _plugins = LoadPlugins();
        var waiting = _waiting!;
        _waiting = null;
        new MainWindow(_plugins, paths.Concat(waiting).ToList()).Show();
        RegisterQuietly(_plugins);
        await UpdateAfterStartAsync();
    }

    /// <summary>
    /// 창을 띄운 뒤 새 버전을 확인해서, 있으면 받아서 다시 켠다. 열어 둔 파일은 새 버전이 다시 연다.
    /// 확인하는 사이에 고친 내용이 생겼으면 묻지 않고 건너뛰고 다음에 켤 때 한다.
    /// </summary>
    private async Task UpdateAfterStartAsync()
    {
        if (!Settings.Current.AutoUpdate) return;
        var (_, release) = await Updater.CheckAsync();
        if (release is null || RoboaViewer.App.MainWindow.HasUnsavedChanges) return;
        RoboaViewer.App.MainWindow.SetAllEnabled(false);
        if (await Updater.InstallAsync(release, RoboaViewer.App.MainWindow.FilesToReopen()))
        {
            RoboaViewer.App.MainWindow.ClosingForUpdate = true;
            Shutdown();
            return;
        }
        RoboaViewer.App.MainWindow.SetAllEnabled(true);
    }

    private void OpenFromOtherProcess(IReadOnlyList<string> paths)
    {
        if (_waiting is not null) _waiting.AddRange(paths);
        else RoboaViewer.App.MainWindow.OpenExternal(paths);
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
