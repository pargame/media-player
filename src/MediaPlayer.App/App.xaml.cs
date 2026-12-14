using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace MediaPlayer.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var plugins = PluginHost.Load(Path.Combine(AppContext.BaseDirectory, "plugins"));
        switch (e.Args.FirstOrDefault())
        {
            case "--register":
                FileAssociations.Register(plugins);
                Shutdown();
                return;
            case "--unregister":
                FileAssociations.Unregister();
                Shutdown();
                return;
        }
        var window = new MainWindow(plugins, e.Args.FirstOrDefault());
        window.Show();
        _ = CheckForUpdateAsync(window);
    }

    private static async Task CheckForUpdateAsync(MainWindow window)
    {
        if (await Task.Run(() => Updater.DownloadAsync()) is { } version)
            window.ShowStatus($"새 버전 {version}을 받아 두었어요. 다음에 켤 때 바뀌어요.");
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Updater.ApplyOnExit();
        base.OnExit(e);
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(e.Exception.Message, "오류가 났어요", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
