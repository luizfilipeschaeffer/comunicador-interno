using System.Windows;
using ComunicadorInterno.Shared;

namespace ComunicadorInterno.Installer;

public partial class App : System.Windows.Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += (_, args) =>
        {
            // Quiet: sem MessageBox
            var a = e.Args ?? [];
            if (!QuietUpdateRunner.IsQuietUpdate(a) && !QuietUninstallRunner.IsQuietUninstall(a))
            {
                MessageBox.Show(
                    args.Exception.ToString(),
                    "Comunicador Interno",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            args.Handled = true;
        };

        var args = e.Args ?? [];
        if (args.Any(a => string.Equals(a, "--self-check", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                InstallEngine.SelfCheckDesktopInstallCleanup();
                AppSelfInstall.SelfCheck();
                QuietUpdateTask.SelfCheck();
                Shutdown(0);
            }
            catch (Exception ex)
            {
                try
                {
                    System.Console.Error.WriteLine(ex.Message);
                }
                catch { /* WinExe sem console */ }
                MessageBox.Show(ex.Message, "Self-check falhou", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(1);
            }
            return;
        }

        var uninstall = InstallEngine.IsUninstallMode(args);
        var quietUpdate = QuietUpdateRunner.IsQuietUpdate(args);
        var quietUninstall = QuietUninstallRunner.IsQuietUninstall(args);
        var alreadyLocal = args.Any(a =>
            string.Equals(a, "--local", StringComparison.OrdinalIgnoreCase));

        // Quiet update / Uninstall.exe em ProgramData já é local; Install em UNC relauncha
        if (!uninstall && !quietUpdate && !quietUninstall && !alreadyLocal)
        {
            if (InstallEngine.TryRelaunchFromLocalIfNeeded(out var relaunchError))
            {
                Shutdown();
                return;
            }

            if (!string.IsNullOrWhiteSpace(relaunchError))
            {
                var exeName = System.IO.Path.GetFileName(Environment.ProcessPath) ?? "Install.exe";
                MessageBox.Show(
                    "Não foi possível preparar o instalador a partir da rede.\n\n" + relaunchError +
                    $"\n\nCopie o {exeName} para a Área de Trabalho e execute de lá.",
                    "Comunicador Interno — Instalador",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        if (quietUpdate && !alreadyLocal)
        {
            // De UNC: copia local e relauncha silencioso
            if (InstallEngine.TryRelaunchQuietUpdateFromLocalIfNeeded(args, out _))
            {
                Shutdown();
                return;
            }
        }

        if (quietUpdate)
        {
            var code = QuietUpdateRunner.Run(args);
            Shutdown(code);
            return;
        }

        if (quietUninstall)
        {
            var code = QuietUninstallRunner.Run(args);
            Shutdown(code);
            return;
        }

        base.OnStartup(e);
        Window window = uninstall
            ? new UninstallWindow(ParseAppArg(args))
            : new MainWindow();
        MainWindow = window;
        window.Show();
    }

    private static string? ParseAppArg(string[] args)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], "--app", StringComparison.OrdinalIgnoreCase)
                || string.Equals(args[i], "-a", StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        }
        return null;
    }
}
