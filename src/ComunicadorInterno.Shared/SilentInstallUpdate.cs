using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.AccessControl;
using System.Security.Principal;

namespace ComunicadorInterno.Shared;

/// <summary>
/// Localiza o Install.exe (GitHub Releases → HTTP server → ProgramData) e dispara update silencioso via CLI.
/// Sem UI — CreateNoWindow.
/// </summary>
public static class SilentInstallUpdate
{
    public const string DefaultGitHubRepo = "luizfilipeschaeffer/comunicador-interno";
    public const string DefaultReleaseAsset = "Install.exe";
    public const string DefaultServerUrl = "http://192.168.60.162:5050";
    public const string InstallPackageApiPath = "/api/releases/install-package";

    public static string InstallerDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "ComunicadorInterno", "Installer");

    public static string LocalInstallExePath => Path.Combine(InstallerDir, "Install.exe");

    public static string GitHubRepo
    {
        get
        {
            var repo = Environment.GetEnvironmentVariable("COMUNICADOR_RELEASE_REPO");
            if (string.IsNullOrWhiteSpace(repo))
                repo = DefaultGitHubRepo;
            return repo.Trim().Trim('/');
        }
    }

    public static string ReleaseAssetName
    {
        get
        {
            var asset = Environment.GetEnvironmentVariable("COMUNICADOR_RELEASE_ASSET");
            if (string.IsNullOrWhiteSpace(asset))
                asset = DefaultReleaseAsset;
            return asset.Trim();
        }
    }

    /// <summary>URL canônica do latest Install.exe no GitHub Releases.</summary>
    public static string LatestReleaseDownloadUrl =>
        $"https://github.com/{GitHubRepo}/releases/latest/download/{ReleaseAssetName}";

    /// <summary>URL de um asset em um tag específico (ex. v2026.03.04.0849).</summary>
    public static string ReleaseDownloadUrl(string versionTag)
    {
        var tag = versionTag.Trim();
        if (!tag.StartsWith('v') && !tag.StartsWith('V'))
            tag = "v" + tag;
        return $"https://github.com/{GitHubRepo}/releases/download/{tag}/{ReleaseAssetName}";
    }

    /// <summary>True se hashes diferem (ou local vazio e remoto preenchido).</summary>
    public static bool ShouldRefresh(string? localHash, string? remoteHash)
    {
        if (string.IsNullOrWhiteSpace(remoteHash))
            return false;
        if (string.IsNullOrWhiteSpace(localHash))
            return true;
        return !string.Equals(localHash.Trim(), remoteHash.Trim(), StringComparison.OrdinalIgnoreCase);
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

    public static bool IsHttpUrl(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;
        return path.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
               || path.StartsWith("http://", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Garante Install.exe local fresco: URL do release (hint) → latest GitHub → HTTP do server.
    /// </summary>
    public static bool TryRefreshLocal(string? serverUrl = null, string? packageUrl = null)
    {
        if (!string.IsNullOrWhiteSpace(packageUrl) && IsHttpUrl(packageUrl)
            && RefreshLocalFromUrl(packageUrl))
            return true;

        if (RefreshLocalFromUrl(LatestReleaseDownloadUrl))
            return true;

        return RefreshLocalFromServer(ResolveServerUrl(serverUrl));
    }

    /// <summary>Baixa Install.exe de uma URL HTTPS/HTTP para ProgramData.</summary>
    public static bool RefreshLocalFromUrl(string url, string? expectedSha256 = null)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(url) || !IsHttpUrl(url))
                return false;

            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("ComunicadorInterno");
            using var resp = http.GetAsync(url.Trim()).GetAwaiter().GetResult();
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

                if (!string.IsNullOrWhiteSpace(expectedSha256))
                {
                    try
                    {
                        var got = FileSha256.ComputeFile(tmp);
                        if (!string.Equals(got, expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
                            return false;
                    }
                    catch
                    {
                        return false;
                    }
                }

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

    /// <summary>Baixa Install.exe via HTTP do server LAN (fallback).</summary>
    public static bool RefreshLocalFromServer(string? serverUrl = null)
    {
        try
        {
            var baseUrl = ResolveServerUrl(serverUrl);
            return RefreshLocalFromUrl(baseUrl + InstallPackageApiPath);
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
    /// <param name="hintPackagePath">URL HTTPS do Install.exe (release) ou path local legado</param>
    /// <param name="serverUrl">base HTTP do server (fallback)</param>
    public static bool TryStart(string app = "client", string? hintPackagePath = null, string? serverUrl = null)
    {
        var packageUrl = IsHttpUrl(hintPackagePath) ? hintPackagePath : null;
        TryRefreshLocal(serverUrl, packageUrl);

        var filter = QuietUpdateTask.NormalizeApp(
            string.IsNullOrWhiteSpace(app) ? "client" : app);

        // Preferir tarefa SYSTEM (UAC só na 1ª instalação) — nunca prompt de user session.
        QuietUpdateTask.Ensure(filter);
        if (QuietUpdateTask.TryRun(filter))
            return true;

        // Reparo: só se já elevated e Install local existe (sem novo UAC).
        if (!QuietUpdateTask.IsProcessElevated())
        {
            AppFileLog.Warn("Update",
                $"TryStart: tarefa SYSTEM indisponível app={filter} (sem UAC fallback)");
            return false;
        }

        var exe = ResolveFreshInstallExe(hintPackagePath);
        if (exe is null || !File.Exists(exe))
        {
            AppFileLog.Warn("Update", "TryStart: Install.exe não encontrado (elevated repair)");
            return false;
        }

        var fromLocalCache = string.Equals(
            Path.GetFullPath(exe),
            Path.GetFullPath(LocalInstallExePath),
            StringComparison.OrdinalIgnoreCase);
        var args = fromLocalCache
            ? $"--quiet --update --app {filter} --local"
            : $"--quiet --update --app {filter}";

        try
        {
            var started = Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                Arguments = args,
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = Path.GetDirectoryName(exe) ?? ""
            });
            if (started is null)
            {
                AppFileLog.Warn("Update", $"TryStart repair Process.Start null exe={exe}");
                return false;
            }

            AppFileLog.Info("Update", $"TryStart repair ok app={filter} pid={started.Id}");
            return true;
        }
        catch (Exception ex)
        {
            AppFileLog.Error("Update", $"TryStart repair fail app={filter}: {ex.Message}");
            return false;
        }
    }

    /// <summary>Preferir cache ProgramData após refresh; env override se existir.</summary>
    public static string? ResolveFreshInstallExe(string? hintPackagePath = null)
    {
        try
        {
            var env = Environment.GetEnvironmentVariable("COMUNICADOR_INSTALL_EXE");
            if (!string.IsNullOrWhiteSpace(env) && File.Exists(env))
                return Path.GetFullPath(env);

            if (File.Exists(LocalInstallExePath))
                return LocalInstallExePath;

            return ResolveInstallExe(hintPackagePath);
        }
        catch
        {
            return ResolveInstallExe(hintPackagePath);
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

            var uninstall = Path.Combine(InstallerDir, "Uninstall.exe");
            if (File.Exists(uninstall))
                return uninstall;

            if (!string.IsNullOrWhiteSpace(hintPackagePath) && !IsHttpUrl(hintPackagePath))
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
}
