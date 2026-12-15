using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace MediaPlayer.App;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var argument = e.Args.FirstOrDefault();
        switch (argument)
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

        Themes.EnsureApplied();
        // 새 버전이 있으면 창을 열기 전에 업데이트한다. 업데이트 창을 닫아도 앱이 끝나지 않도록 그동안은 직접 끝낸다.
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        if (await Updater.UpdateBeforeStartAsync(argument))
        {
            Shutdown();
            return;
        }
        var plugins = LoadPlugins();
        new MainWindow(plugins, argument).Show();
        ShutdownMode = ShutdownMode.OnLastWindowClose;
        RegisterQuietly(plugins);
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
