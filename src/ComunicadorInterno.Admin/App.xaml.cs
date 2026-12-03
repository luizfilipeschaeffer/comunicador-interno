using ComunicadorInterno.Shared;

namespace ComunicadorInterno.Admin;

public partial class App : System.Windows.Application
{
    private SingleInstanceGuard? _guard;

    protected override void OnStartup(System.Windows.StartupEventArgs e)
    {
        // Instala na pasta registrada (ou LocalAppData) e cria atalho; se veio do share, relauncha e sai
        if (AppSelfInstall.Ensure(
                AppSelfInstall.ResolveUserInstallDir("Admin"),
                "ComunicadorInterno.Admin.exe",
                "Comunicador Interno — Admin",
                appFolder: "Admin"))
        {
            Shutdown();
            return;
        }

        if (!SingleInstanceGuard.TryAcquire("ComunicadorInterno.Admin", out _guard))
        {
            Shutdown();
            return;
        }

        base.OnStartup(e);
        var background = (e.Args ?? []).Any(a =>
            string.Equals(a, "--background", StringComparison.OrdinalIgnoreCase));
        var window = new MainWindow(startInBackground: background);
        MainWindow = window;
        _guard!.OnActivate = () => window.Dispatcher.Invoke(window.BringToFront);
        if (background)
        {
            window.ShowInTaskbar = false;
            window.WindowState = System.Windows.WindowState.Minimized;
            window.Show();
            window.Hide();
        }
        else
        {
            window.Show();
        }
    }

    protected override void OnExit(System.Windows.ExitEventArgs e)
    {
        _guard?.Dispose();
        base.OnExit(e);
    }
}
