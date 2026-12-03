using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.AccessControl;
using System.Security.Principal;

namespace ComunicadorInterno.Shared;

/// <summary>
/// Localiza o Install.exe (share → HTTP → ProgramData) e dispara update silencioso via CLI.
/// Sem UI — CreateNoWindow.
/// </summary>
public static class SilentInstallUpdate
{
    public const string DefaultShareRoot = @"\\192.168.60.160\Instalacao\ComunicadorInterno";
    public const string DefaultServerUrl = "http://192.168.60.162:5050";
    public const string InstallPackageApiPath = "/api/releases/install-package";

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

    public static string ResolveServerUrl(string? hint = null)
    {
        if (!string.IsNullOrWhiteSpace(hint))
            return hint.Trim().TrimEnd('/');

        var env = Environment.GetEnvironmentVariable("COMUNICADOR_ADVERTISE_URL");
        if (!string.IsNullOrWhiteSpace(env))
            return env.Trim().TrimEnd('/');

        return DefaultServerUrl;
    }

    /// <summary>
    /// Garante Install.exe local fresco: UNC se acessível; senão HTTP do server
    /// (SYSTEM da tarefa agendada costuma não ler o share autenticado).
    /// </summary>
    public static bool TryRefreshLocal(string? serverUrl = null)
    {
        if (RefreshLocalFromShare())
            return true;
        return RefreshLocalFromServer(ResolveServerUrl(serverUrl));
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
                        return true; // já fresco
                }
                catch
                {
                    // se não leu hash, tenta copiar mesmo assim
                }
            }

            EnsureInstallerDirAcl();
            ReplaceLocalInstallFile(shareInstall);
            return File.Exists(LocalInstallExePath);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Baixa Install.exe via HTTP (funciona como SYSTEM sem SMB).</summary>
    public static bool RefreshLocalFromServer(string? serverUrl = null)
    {
        try
        {
            var baseUrl = ResolveServerUrl(serverUrl);
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            using var resp = http.GetAsync(baseUrl + InstallPackageApiPath)
                .GetAwaiter().GetResult();
            if (!resp.IsSuccessStatusCode)
                return false;

            EnsureInstallerDirAcl();
            var tmp = LocalInstallExePath + ".download";
            try
            {
                using (var fs = File.Create(tmp))
                    resp.Content.CopyToAsync(fs).GetAwaiter().GetResult();

                if (new FileInfo(tmp).Length < 1024)
                    return false;

                if (File.Exists(LocalInstallExePath))
                {
                    try
                    {
                        if (!ShouldRefresh(
                                FileSha256.ComputeFile(LocalInstallExePath),
                                FileSha256.ComputeFile(tmp)))
                            return true;
                    }
                    catch { /* substitui mesmo assim */ }
                }

                ReplaceLocalInstallFile(tmp);
                return File.Exists(LocalInstallExePath);
            }
            finally
            {
                try { File.Delete(tmp); } catch { /* ignore */ }
            }
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Users Modify — evita cache ProgramData só gravável por SYSTEM.</summary>
    public static void EnsureInstallerDirAcl()
    {
        Directory.CreateDirectory(InstallerDir);
        if (!OperatingSystem.IsWindows())
            return;
        try
        {
            var di = new DirectoryInfo(InstallerDir);
            var ds = di.GetAccessControl();
            var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
            ds.AddAccessRule(new FileSystemAccessRule(
                users,
                FileSystemRights.Modify,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            di.SetAccessControl(ds);
        }
        catch { /* best-effort */ }
    }

    /// <summary>Overwrite via rename — File.Copy direto falha se Install.exe local estiver em uso/ACL.</summary>
    private static void ReplaceLocalInstallFile(string sourcePath)
    {
        EnsureInstallerDirAcl();
        var dest = LocalInstallExePath;
        var staged = dest + ".new";
        File.Copy(sourcePath, staged, overwrite: true);

        if (!File.Exists(dest))
        {
            File.Move(staged, dest);
            return;
        }

        var backup = dest + ".old";
        try { if (File.Exists(backup)) File.Delete(backup); } catch { /* ignore */ }

        try
        {
            File.Move(dest, backup, overwrite: true);
        }
        catch
        {
            // Destino travado: tenta overwrite clássico; se falhar, deixa .new e usa share no TryStart
            try
            {
                File.Copy(staged, dest, overwrite: true);
                try { File.Delete(staged); } catch { /* ignore */ }
                return;
            }
            catch
            {
                try { File.Delete(staged); } catch { /* ignore */ }
                throw;
            }
        }

        try
        {
            File.Move(staged, dest, overwrite: true);
        }
        catch
        {
            try { if (!File.Exists(dest) && File.Exists(backup)) File.Move(backup, dest, overwrite: true); }
            catch { /* ignore */ }
            throw;
        }

        try { File.Delete(backup); } catch { /* ignore */ }
    }

    /// <param name="app">client | admin | admin-simple | all — nunca omitir; default client evita abrir Admin por acidente</param>
    /// <param name="hintPackagePath">ignorado para origem — refresh sempre usa share/HTTP; mantido por compat</param>
    /// <param name="serverUrl">base HTTP do server (fallback quando UNC falha)</param>
    public static bool TryStart(string app = "client", string? hintPackagePath = null, string? serverUrl = null)
    {
        _ = hintPackagePath;
        TryRefreshLocal(serverUrl);

        var exe = ResolveFreshInstallExe();
        if (exe is null)
            return false;

        var filter = string.IsNullOrWhiteSpace(app) ? "all" : app.Trim().ToLowerInvariant();
        // --local só se o exe for o cache ProgramData; se for share/HTTP path, deixa o Install
        // copiar/relaunch (ACL em ProgramData\Installer às vezes impede overwrite do cache).
        var fromLocalCache = string.Equals(
            Path.GetFullPath(exe),
            Path.GetFullPath(LocalInstallExePath),
            StringComparison.OrdinalIgnoreCase);
        var args = fromLocalCache
            ? $"--quiet --update --app {filter} --local"
            : $"--quiet --update --app {filter}";

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                Arguments = args,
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

    /// <summary>
    /// Nunca preferir Install.exe local defasado quando o share (ou download fresco) estiver acessível.
    /// </summary>
    public static string? ResolveFreshInstallExe()
    {
        try
        {
            var env = Environment.GetEnvironmentVariable("COMUNICADOR_INSTALL_EXE");
            if (!string.IsNullOrWhiteSpace(env) && File.Exists(env))
                return Path.GetFullPath(env);

            string? share = null;
            try
            {
                if (File.Exists(ShareInstallExePath))
                    share = ShareInstallExePath;
            }
            catch { /* UNC inacessível */ }

            var local = File.Exists(LocalInstallExePath) ? LocalInstallExePath : null;

            if (share is not null && local is not null)
            {
                try
                {
                    if (ShouldRefresh(FileSha256.ComputeFile(local), FileSha256.ComputeFile(share)))
                        return share; // cache velho / ACL bloqueou refresh
                }
                catch
                {
                    return share;
                }

                return local;
            }

            if (share is not null)
                return share;
            if (local is not null)
                return local;

            return ResolveInstallExe();
        }
        catch
        {
            return ResolveInstallExe();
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
