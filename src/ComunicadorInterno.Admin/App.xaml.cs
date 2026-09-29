using ComunicadorInterno.Shared;

namespace ComunicadorInterno.Admin;

public partial class App : System.Windows.Application
{
    private SingleInstanceGuard? _guard;

    protected override void OnStartup(System.Windows.StartupEventArgs e)
    {
        if (!SingleInstanceGuard.TryAcquire("ComunicadorInterno.Admin", out _guard))
        {
            Shutdown();
            return;
        }

        base.OnStartup(e);
        var window = new MainWindow();
        MainWindow = window;
        _guard!.OnActivate = () => window.Dispatcher.Invoke(window.BringToFront);
        window.Show();
    }

    protected override void OnExit(System.Windows.ExitEventArgs e)
    {
        _guard?.Dispose();
        base.OnExit(e);
    }
}
