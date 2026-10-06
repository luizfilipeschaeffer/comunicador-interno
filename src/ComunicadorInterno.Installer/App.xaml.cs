using System.Windows;

namespace ComunicadorInterno.Installer;

public partial class App : System.Windows.Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(
                args.Exception.ToString(),
                "Comunicador Interno",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            args.Handled = true;
        };

        var args = e.Args ?? [];
        var uninstall = InstallEngine.IsUninstallMode(args);
        var alreadyLocal = args.Any(a =>
            string.Equals(a, "--local", StringComparison.OrdinalIgnoreCase));

        // Uninstall.exe em ProgramData já é local; Install em UNC ainda relauncha
        if (!uninstall && !alreadyLocal)
        {
            if (InstallEngine.TryRelaunchFromLocalIfNeeded(out var relaunchError))
            {
                Shutdown();
                return;
            }

            if (!string.IsNullOrWhiteSpace(relaunchError))
            {
                MessageBox.Show(
                    "Não foi possível preparar o instalador a partir da rede.\n\n" + relaunchError +
                    "\n\nCopie o Install.exe para a Área de Trabalho e execute de lá.",
                    "Comunicador Interno — Instalador",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        base.OnStartup(e);
        Window window = uninstall ? new UninstallWindow() : new MainWindow();
        MainWindow = window;
        window.Show();
    }
}
