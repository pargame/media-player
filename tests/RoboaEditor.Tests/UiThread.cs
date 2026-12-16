using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Threading;
using RoboaEditor.App;

namespace RoboaEditor.Tests;

/// <summary>앱의 화면을 만드는 시험이 함께 쓰는 스레드. 앱은 자원과 움직임을 한 스레드에서 나눠 쓰므로 시험마다 따로 만들면 부딪힌다.</summary>
internal static class UiThread
{
    private static readonly Lazy<Dispatcher> Shared = new(() =>
    {
        var ready = new TaskCompletionSource<Dispatcher>();
        var thread = new Thread(() =>
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources = new ResourceDictionary { Source = new Uri($"/{typeof(ViewerPane).Assembly.GetName().Name};component/Theme.xaml", UriKind.Relative) };
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            ready.SetResult(Dispatcher.CurrentDispatcher);
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return ready.Task.GetAwaiter().GetResult();
    });

    public static void Run(Action work)
    {
        ExceptionDispatchInfo? failure = null;
        Shared.Value.Invoke(() =>
        {
            try
            {
                work();
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
        });
        failure?.Throw();
    }
}
