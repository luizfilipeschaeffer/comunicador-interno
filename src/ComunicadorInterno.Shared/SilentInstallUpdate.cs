using System.Diagnostics;
using System.IO;

namespace ComunicadorInterno.Shared;

/// <summary>
/// Localiza o Install.exe (ProgramData / share) e dispara update silencioso via CLI.
/// Sem UI — CreateNoWindow.
/// </summary>
public static class SilentInstallUpdate
{
    public const string DefaultShareRoot = @"\\192.168.60.160\Instalacao\ComunicadorInterno";

    public static string InstallerDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "ComunicadorInterno", "Installer");

    public static string LocalInstallExePath => Path.Combine(InstallerDir, "Install.exe");

    /// <param name="app">client | admin | admin-simple | all — nunca omitir; default client evita abrir Admin por acidente</param>
    /// <param name="hintPackagePath">caminho de um pacote no share (opcional) para achar Install.exe ao lado</param>
    public static bool TryStart(string app = "client", string? hintPackagePath = null)
    {
        var installExe = ResolveInstallExe(hintPackagePath);
        if (installExe is null)
            return false;

        var filter = string.IsNullOrWhiteSpace(app) ? "all" : app.Trim().ToLowerInvariant();
        try
        {
            // Copia para ProgramData se veio do share (evita UNC + permite SYSTEM/user)
            EnsureLocalCopy(installExe);

            var exe = File.Exists(LocalInstallExePath) ? LocalInstallExePath : installExe;
            Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                Arguments = $"--quiet --update --app {filter} --local",
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = Path.GetDirectoryName(exe) ?? ""
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static string? ResolveInstallExe(string? hintPackagePath = null)
    {
        try
        {
            var env = Environment.GetEnvironmentVariable("COMUNICADOR_INSTALL_EXE");
            if (!string.IsNullOrWhiteSpace(env) && File.Exists(env))
                return Path.GetFullPath(env);

            if (File.Exists(LocalInstallExePath))
                return LocalInstallExePath;

            // Uninstall.exe é o mesmo binário do Install
            var uninstall = Path.Combine(InstallerDir, "Uninstall.exe");
            if (File.Exists(uninstall))
                return uninstall;

            var share = Environment.GetEnvironmentVariable("COMUNICADOR_SHARE_ROOT");
            if (string.IsNullOrWhiteSpace(share))
                share = DefaultShareRoot;
            var shareInstall = Path.Combine(share.TrimEnd('\\', '/'), "Install.exe");
            if (File.Exists(shareInstall))
                return shareInstall;

            if (!string.IsNullOrWhiteSpace(hintPackagePath))
            {
                var dir = Path.GetDirectoryName(hintPackagePath.Trim());
                for (var i = 0; i < 4 && !string.IsNullOrWhiteSpace(dir); i++)
                {
                    var candidate = Path.Combine(dir, "Install.exe");
                    if (File.Exists(candidate))
                        return candidate;
                    dir = Path.GetDirectoryName(dir);
                }
            }
        }
        catch { /* ignore */ }

        return null;
    }

    private static void EnsureLocalCopy(string source)
    {
        try
        {
            if (string.Equals(Path.GetFullPath(source), Path.GetFullPath(LocalInstallExePath),
                    StringComparison.OrdinalIgnoreCase))
                return;

            Directory.CreateDirectory(InstallerDir);
            File.Copy(source, LocalInstallExePath, overwrite: true);
        }
        catch { /* sem permissão — usa o source direto */ }
    }
}
