using System.Diagnostics;
using System.IO;

namespace ComunicadorInterno.Shared;

/// <summary>
/// Localiza o Install.exe (share → ProgramData) e dispara update silencioso via CLI.
/// Sem UI — CreateNoWindow.
/// </summary>
public static class SilentInstallUpdate
{
    public const string DefaultShareRoot = @"\\192.168.60.160\Instalacao\ComunicadorInterno";

    public static string InstallerDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "ComunicadorInterno", "Installer");

    public static string LocalInstallExePath => Path.Combine(InstallerDir, "Install.exe");

    public static string ShareRoot
    {
        get
        {
            var share = Environment.GetEnvironmentVariable("COMUNICADOR_SHARE_ROOT");
            if (string.IsNullOrWhiteSpace(share))
                share = DefaultShareRoot;
            return share.TrimEnd('\\', '/');
        }
    }

    public static string ShareInstallExePath => Path.Combine(ShareRoot, "Install.exe");

    /// <summary>True se hashes diferem (ou um dos lados vazio).</summary>
    public static bool ShouldRefresh(string? localHash, string? shareHash)
    {
        if (string.IsNullOrWhiteSpace(shareHash))
            return false;
        if (string.IsNullOrWhiteSpace(localHash))
            return true;
        return !string.Equals(localHash.Trim(), shareHash.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Copia Install.exe do UNC para ProgramData quando o share for mais novo / diferente.</summary>
    public static bool RefreshLocalFromShare()
    {
        try
        {
            var shareInstall = ShareInstallExePath;
            if (!File.Exists(shareInstall))
                return false;

            if (File.Exists(LocalInstallExePath))
            {
                try
                {
                    if (!ShouldRefresh(
                            FileSha256.ComputeFile(LocalInstallExePath),
                            FileSha256.ComputeFile(shareInstall)))
                        return false;
                }
                catch
                {
                    // se não leu hash, tenta copiar mesmo assim
                }
            }

            Directory.CreateDirectory(InstallerDir);
            File.Copy(shareInstall, LocalInstallExePath, overwrite: true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <param name="app">client | admin | admin-simple | all — nunca omitir; default client evita abrir Admin por acidente</param>
    /// <param name="hintPackagePath">ignorado para origem — refresh sempre usa o share; mantido por compat</param>
    public static bool TryStart(string app = "client", string? hintPackagePath = null)
    {
        _ = hintPackagePath;
        RefreshLocalFromShare();

        var installExe = ResolveInstallExe();
        if (installExe is null)
            return false;

        var filter = string.IsNullOrWhiteSpace(app) ? "all" : app.Trim().ToLowerInvariant();
        try
        {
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

            // Preferir share se existir (fonte da verdade); local é cache
            if (File.Exists(ShareInstallExePath))
                return ShareInstallExePath;

            if (File.Exists(LocalInstallExePath))
                return LocalInstallExePath;

            var uninstall = Path.Combine(InstallerDir, "Uninstall.exe");
            if (File.Exists(uninstall))
                return uninstall;

            if (!string.IsNullOrWhiteSpace(hintPackagePath))
            {
                var hint = hintPackagePath.Trim();
                if (hint.EndsWith("Install.exe", StringComparison.OrdinalIgnoreCase) && File.Exists(hint))
                    return hint;

                var dir = Path.GetDirectoryName(hint);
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
