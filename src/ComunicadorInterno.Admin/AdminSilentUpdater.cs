using System.Diagnostics;
using System.IO;
using ComunicadorInterno.Shared;

namespace ComunicadorInterno.Admin;

internal static class AdminSilentUpdater
{
    public static async Task TryUpdateAsync(HubClient hub)
    {
        try
        {
            var release = await hub.GetReleaseAsync("admin");
            if (release is null || string.IsNullOrWhiteSpace(release.PackagePath))
                return;
            if (!AppVersion.IsNewer(release.Version, AppVersion.Current))
                return;
            if (!File.Exists(release.PackagePath))
                return;

            var current = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(current) || !File.Exists(current))
                return;

            var dir = Path.GetDirectoryName(current)!;
            var pending = Path.Combine(dir, "ComunicadorInterno.Admin.exe.pending");
            File.Copy(release.PackagePath, pending, overwrite: true);

            var bat = Path.Combine(Path.GetTempPath(), "comunicador-admin-update.cmd");
            var script =
                $"""
                @echo off
                timeout /t 2 /nobreak >nul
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

            System.Windows.Application.Current?.Dispatcher.Invoke(() =>
            {
                try { System.Windows.Application.Current.Shutdown(); }
                catch { Environment.Exit(0); }
            });
        }
        catch
        {
            // update best-effort e silencioso
        }
    }
}
