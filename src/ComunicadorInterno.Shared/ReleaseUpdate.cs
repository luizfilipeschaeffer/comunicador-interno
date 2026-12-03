namespace ComunicadorInterno.Shared;

/// <summary>
/// Gate de update voluntário: compara release do servidor com o binário local.
/// Force (UpdateAvailable) não passa por aqui — Admin mandou.
/// </summary>
public static class ReleaseUpdate
{
    public static string CanonicalInstallPackagePath => SilentInstallUpdate.ShareInstallExePath;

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

    public static async Task<bool> TryQuietUpdateIfNeededAsync(
        HubClient hub,
        string app,
        CancellationToken ct = default)
    {
        try
        {
            var release = await hub.GetReleaseAsync(app, ct);
            if (!LocalNeedsUpdate(release))
                return false;
            // SYSTEM sem SMB: TryStart refresca via HTTP do ServerUrl do hub
            return SilentInstallUpdate.TryStart(app, serverUrl: hub.ServerUrl);
        }
        catch
        {
            return false;
        }
    }
}
