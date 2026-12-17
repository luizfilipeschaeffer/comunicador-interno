using System.Diagnostics;
using System.IO;
using ComunicadorInterno.Shared;

namespace ComunicadorInterno.Installer;

/// <summary>
/// Antes de aplicar o payload, o Install.exe quiet (SYSTEM) confere se existe um Install.exe mais novo
/// (server LAN → GitHub), baixa para o cache em ProgramData e relança a versão nova.
/// Antes a tarefa periódica só reaplicava o payload antigo em cache e nunca atualizava nada.
/// </summary>
internal static class InstallerSelfRefresh
{
    public const string NoSelfRefreshFlag = "--no-self-refresh";

    /// <returns>true se relançou um Install.exe mais novo — o chamador deve sair.</returns>
    public static bool TryRefreshAndRelaunch(string[] args)
    {
        if (args.Any(a => string.Equals(a, NoSelfRefreshFlag, StringComparison.OrdinalIgnoreCase)))
            return false;

        if (!QuietUpdateTask.IsProcessElevated())
        {
            AppFileLog.Warn("Installer", "self-refresh: sem privilégio — pulando");
            return false;
        }

        try
        {
            var current = AppVersion.Current;
            var (url, sha, version, source) = ResolveNewer(current);
            if (url is null)
            {
                AppFileLog.Info("Installer", $"self-refresh: Install.exe já é o mais novo ({current})");
                return false;
            }

            AppFileLog.Info("Installer",
                $"self-refresh: {current} → {version} via {source} sha={(string.IsNullOrWhiteSpace(sha) ? "(sem)" : sha)}");

            if (!SilentInstallUpdate.RefreshLocalFromUrl(url, sha))
            {
                AppFileLog.Warn("Installer", "self-refresh: download falhou — aplicando payload atual");
                return false;
            }

            var cached = SilentInstallUpdate.LocalInstallExePath;
            var cachedVersion = ReadFileVersion(cached);
            if (!AppVersion.IsNewer(cachedVersion, current))
            {
                // Evita loop de relaunch se o arquivo baixado não for de fato mais novo.
                AppFileLog.Warn("Installer",
                    $"self-refresh: cache {cachedVersion} não é mais novo que {current} — sem relaunch");
                return false;
            }

            var forwarded = args
                .Where(a => !string.Equals(a, NoSelfRefreshFlag, StringComparison.OrdinalIgnoreCase)
                            && !string.Equals(a, "--local", StringComparison.OrdinalIgnoreCase))
                .Select(a => a.Contains(' ') ? $"\"{a}\"" : a)
                .Append("--local")
                .Append(NoSelfRefreshFlag);

            var started = Process.Start(new ProcessStartInfo
            {
                FileName = cached,
                Arguments = string.Join(" ", forwarded),
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = Path.GetDirectoryName(cached) ?? ""
            });
            if (started is null)
            {
                AppFileLog.Error("Installer", "self-refresh: Process.Start null — aplicando payload atual");
                return false;
            }

            AppFileLog.Info("Installer", $"self-refresh: relaunch {cachedVersion} pid={started.Id}");
            return true;
        }
        catch (Exception ex)
        {
            AppFileLog.Error("Installer", "self-refresh fail: " + ex.Message);
            return false;
        }
    }

    private static (string? Url, string? Sha, string? Version, string Source) ResolveNewer(string current)
    {
        // 1) Server LAN: rápido, sem depender de internet, com SHA256 calculado no upload.
        var info = SilentInstallUpdate.TryGetServerInstallInfoAsync().GetAwaiter().GetResult();
        if (info is not null && AppVersion.IsNewer(info.Version, current))
        {
            var url = SilentInstallUpdate.ResolveServerUrl() + SilentInstallUpdate.InstallPackageApiPath;
            return (url, info.Sha256, info.Version, "server");
        }

        // 2) GitHub Releases (latest) — só do repo oficial.
        var gh = GitHubRelease.TryGetLatestAsync().GetAwaiter().GetResult();
        if (gh is not null
            && AppVersion.IsNewer(gh.Version, current)
            && SilentInstallUpdate.IsTrustedPackageUrl(gh.InstallDownloadUrl))
            return (gh.InstallDownloadUrl, gh.Sha256, gh.Version, "github");

        return (null, null, null, "");
    }

    private static string? ReadFileVersion(string path)
    {
        try
        {
            var v = FileVersionInfo.GetVersionInfo(path).ProductVersion;
            if (string.IsNullOrWhiteSpace(v))
                return null;
            var plus = v.IndexOf('+');
            return plus >= 0 ? v[..plus] : v;
        }
        catch
        {
            return null;
        }
    }
}
