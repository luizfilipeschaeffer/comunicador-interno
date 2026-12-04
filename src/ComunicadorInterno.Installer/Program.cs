using System.Windows;
using ComunicadorInterno.Shared;

namespace ComunicadorInterno.Installer;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        try
        {
            if (args.Any(a => string.Equals(a, "--self-check", StringComparison.OrdinalIgnoreCase)))
            {
                QuietUpdateTask.SelfCheck();
                InstallEngine.SelfCheckDesktopInstallCleanup();
                AppSelfInstall.SelfCheck();
                return;
            }

            // Quiet CLI sem WPF: tarefa SYSTEM (Session 0) trava Application WPF.
            if (QuietUpdateRunner.IsQuietUpdate(args))
            {
                var alreadyLocal = args.Any(a =>
                    string.Equals(a, "--local", StringComparison.OrdinalIgnoreCase));
                if (!alreadyLocal
                    && InstallEngine.TryRelaunchQuietUpdateFromLocalIfNeeded(args, out _))
                    return;

                Environment.ExitCode = QuietUpdateRunner.Run(args);
                return;
            }

            if (QuietUninstallRunner.IsQuietUninstall(args))
            {
                Environment.ExitCode = QuietUninstallRunner.Run(args);
                return;
            }

            var app = new App();
            app.Run();
        }
        catch (Exception ex)
        {
            try
            {
                AppFileLog.Error("Installer", "Main fail: " + ex.Message);
            }
            catch { /* ignore */ }

            try
            {
                if (!QuietUpdateRunner.IsQuietUpdate(args)
                    && !QuietUninstallRunner.IsQuietUninstall(args))
                {
                    MessageBox.Show(
                        "Falha ao iniciar o instalador:\n\n" + ex,
                        "Comunicador Interno — Instalador",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                }
            }
            catch { /* ignore */ }

            Environment.ExitCode = 1;
        }
    }
}
