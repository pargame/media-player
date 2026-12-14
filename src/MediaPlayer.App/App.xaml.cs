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
        new MainWindow(plugins, e.Args.FirstOrDefault()).Show();
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(e.Exception.Message, "오류가 났어요", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
