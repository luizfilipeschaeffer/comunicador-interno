using System.Diagnostics;
using System.IO;
using ComunicadorInterno.Shared;
using WpfMessageBox = System.Windows.MessageBox;
using WpfMessageBoxButton = System.Windows.MessageBoxButton;
using WpfMessageBoxImage = System.Windows.MessageBoxImage;
using WpfMessageBoxResult = System.Windows.MessageBoxResult;

namespace ComunicadorInterno.Admin;

internal static class AdminSilentUpdater
{
    public static async Task TryUpdateAsync(
        HubClient hub,
        bool askConfirm = true,
        bool reportUpToDate = false)
    {
        var app = System.Windows.Application.Current;
        var dispatcher = app?.Dispatcher;
        if (dispatcher is null)
            return;

        try
        {
            var current = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(current) || !File.Exists(current))
                return;

            var release = await hub.GetReleaseAsync("admin");
            if (release is null || string.IsNullOrWhiteSpace(release.PackagePath)
                || !File.Exists(release.PackagePath)
                || !FileSha256.NeedsUpdate(
                    release.PackageSha256, release.Version, current, AppVersion.Current))
            {
                if (reportUpToDate)
                {
                    dispatcher.Invoke(() => WpfMessageBox.Show(
                        $"O Admin já está na versão mais recente ({AppVersion.Current}).",
                        "Comunicador Interno — Admin",
                        WpfMessageBoxButton.OK,
                        WpfMessageBoxImage.Information));
                }

                return;
            }

            if (askConfirm)
            {
                var accept = false;
                dispatcher.Invoke(() =>
                {
                    var result = WpfMessageBox.Show(
                        $"Existe uma atualização disponível ({AppVersion.Current} → {release.Version}).\n\nDeseja atualizar agora?",
                        "Comunicador Interno — Admin",
                        WpfMessageBoxButton.YesNo,
                        WpfMessageBoxImage.Question);
                    accept = result == WpfMessageBoxResult.Yes;
                });
                if (!accept)
                    return;
            }

            UpdateProgressWindow? progress = null;
            dispatcher.Invoke(() =>
            {
                progress = new UpdateProgressWindow();
                progress.SetProgress(0, $"Baixando {release.Version}…");
                progress.Show();
            });

            // Copia com o app ainda em execução para .pending (não sobrescreve o .exe ativo)
            var dir = Path.GetDirectoryName(current)!;
            var pending = Path.Combine(dir, "ComunicadorInterno.Admin.exe.pending");

            await CopyWithProgressAsync(
                release.PackagePath,
                pending,
                p => dispatcher.Invoke(() =>
                    progress?.SetProgress(p, $"Copiando atualização… {p:0}%")));

            dispatcher.Invoke(() => progress?.SetProgress(100, "Finalizando…"));

            var bat = Path.Combine(Path.GetTempPath(), "comunicador-admin-update.cmd");
            var script =
                $"""
                @echo off
                timeout /t 1 /nobreak >nul
                move /y "{pending}" "{current}" >nul
                start "" "{current}"
                del "%~f0"
                """;
            await File.WriteAllTextAsync(bat, script);

            Process.Start(new ProcessStartInfo
            {
                FileName = bat,
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden
            });

            dispatcher.Invoke(() =>
            {
                try { progress?.Close(); } catch { /* ignore */ }
                try { app?.Shutdown(); }
                catch { Environment.Exit(0); }
            });
        }
        catch (Exception ex)
        {
            dispatcher.Invoke(() => WpfMessageBox.Show(
                "Não foi possível atualizar: " + HubError.Describe(ex),
                "Comunicador Interno — Admin",
                WpfMessageBoxButton.OK,
                WpfMessageBoxImage.Warning));
        }
    }

    private static async Task CopyWithProgressAsync(
        string source,
        string destination,
        Action<double> onProgress)
    {
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        await using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

        var total = input.Length;
        var buffer = new byte[81920];
        long copied = 0;
        int read;
        var lastReported = -1;

        while ((read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length))) > 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, read));
            copied += read;
            var pct = total <= 0 ? 100 : (copied * 100.0 / total);
            var rounded = (int)pct;
            if (rounded != lastReported)
            {
                lastReported = rounded;
                onProgress(pct);
            }
        }

        await output.FlushAsync();
        onProgress(100);
    }
}
