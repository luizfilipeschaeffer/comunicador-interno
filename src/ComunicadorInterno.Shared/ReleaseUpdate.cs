namespace ComunicadorInterno.Shared;

/// <summary>
/// Gate de update voluntário: compara versão local com GitHub Releases (e fallback do server LAN).
/// Force (UpdateAvailable) não passa por aqui — Admin mandou.
/// </summary>
public static class ReleaseUpdate
{
    public static string CanonicalInstallPackagePath => SilentInstallUpdate.LatestReleaseDownloadUrl;

    public static bool LocalNeedsUpdate(
        AppReleaseDto? release,
        string? localExePath = null,
        string? localVersion = null)
    {
        localExePath ??= Environment.ProcessPath;
        localVersion ??= AppVersion.Current;
        if (release is null || string.IsNullOrWhiteSpace(localExePath) || !File.Exists(localExePath))
            return false;

        return FileSha256.NeedsUpdate(
            release.PackageSha256, release.Version, localExePath, localVersion);
    }

    /// <summary>
    /// Busca latest no GitHub; se local for inferior, baixa Install.exe e dispara quiet update.
    /// Fallback: metadados do server LAN (GetRelease).
    /// </summary>
    public static async Task<bool> TryQuietUpdateIfNeededAsync(
        HubClient? hub,
        string app,
        CancellationToken ct = default)
    {
        try
        {
            // Server LAN primeiro: é o que o self-refresh SYSTEM usa e não depende de internet.
            var lan = await SilentInstallUpdate.TryGetServerInstallInfoAsync(hub?.ServerUrl, ct);
            if (lan is not null && AppVersion.IsNewer(lan.Version, AppVersion.Current))
                return SilentInstallUpdate.TryStart(app, serverUrl: hub?.ServerUrl);

            var latest = await GitHubRelease.TryGetLatestAsync(ct);
            if (GitHubRelease.LocalNeedsUpdate(latest))
            {
                return SilentInstallUpdate.TryStart(
                    app,
                    hintPackagePath: latest!.InstallDownloadUrl,
                    serverUrl: hub?.ServerUrl);
            }

            // Já na versão do GitHub (ou GitHub inacessível) — tenta metadados do server
            if (hub is null || string.IsNullOrWhiteSpace(hub.ServerUrl))
                return false;

            var release = await hub.GetReleaseAsync(app, ct);
            if (!LocalNeedsUpdate(release))
                return false;
            return SilentInstallUpdate.TryStart(
                app,
                hintPackagePath: release?.PackagePath,
                serverUrl: hub.ServerUrl);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Só consulta se há update no GitHub (para UI/footer), sem instalar.</summary>
    public static async Task<GitHubRelease.LatestInfo?> TryGetNewerGitHubAsync(
        string? localVersion = null,
        CancellationToken ct = default)
    {
        var latest = await GitHubRelease.TryGetLatestAsync(ct);
        return GitHubRelease.LocalNeedsUpdate(latest, localVersion) ? latest : null;
    }
}
