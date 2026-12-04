using System.IO;
using ComunicadorInterno.Shared;

namespace ComunicadorInterno.Client;

/// <summary>
/// Tray / hub: update silencioso via Install.exe (GitHub Releases / HTTP → quiet update).
/// Ponte legado: PackagePath = arquivo local Client.exe (só se existir no disco).
/// </summary>
internal sealed class ClientSilentUpdater
{
    private readonly HubClient _hub;
    private readonly Func<int?> _personId;

    public ClientSilentUpdater(HubClient hub, Func<int?> personId)
    {
        _hub = hub;
        _personId = personId;
    }

    public void OnUpdateAvailable(UpdateAvailableDto update)
    {
        if (!string.Equals(update.App, "client", StringComparison.OrdinalIgnoreCase))
            return;

        var quiet = SilentInstallUpdate.TryStart("client", update.PackagePath, _hub.ServerUrl);
        ClientUpdateCheckTask.RunNow(force: true);

        if (!quiet)
            TryLegacyLocalClientApply(update);

        _ = ReportUpdatingAsync();
    }

    public async Task CheckNowAsync()
    {
        try
        {
            if (string.IsNullOrWhiteSpace(_hub.ServerUrl))
                return;
            var started = await ReleaseUpdate.TryQuietUpdateIfNeededAsync(_hub, "client");
            if (started)
                return;

            var release = await _hub.GetReleaseAsync("client");
            if (release is null || !ReleaseUpdate.LocalNeedsUpdate(release))
                return;
            TryLegacyLocalClientApply(new UpdateAvailableDto(
                release.App, release.Version, release.PackagePath, release.PackageSha256));
        }
        catch { /* silencioso */ }
    }

    /// <summary>
    /// Compat legado: copia PackagePath local (Client.exe) → incoming + apply.
    /// No-op se PackagePath for URL HTTPS ou Install.exe.
    /// </summary>
    internal static bool TryLegacyLocalClientApply(UpdateAvailableDto update)
    {
        try
        {
            var source = update.PackagePath?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(source))
                return false;
            if (SilentInstallUpdate.IsHttpUrl(source))
                return false;
            if (source.EndsWith("Install.exe", StringComparison.OrdinalIgnoreCase))
                return false;
            if (!source.EndsWith("ComunicadorInterno.Client.exe", StringComparison.OrdinalIgnoreCase)
                && !source.EndsWith("\\Client.exe", StringComparison.OrdinalIgnoreCase)
                && !source.EndsWith("/Client.exe", StringComparison.OrdinalIgnoreCase))
                return false;
            if (!File.Exists(source))
                return false;

            ClientServiceConstants.EnsureIncomingDirAcl();
            File.Copy(source, ClientServiceConstants.IncomingExePath, overwrite: true);
            ClientUpdateApplier.WritePending(update.Version ?? AppVersion.Current);
            ClientApplyTask.RunNow();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private async Task ReportUpdatingAsync()
    {
        var personId = _personId();
        if (personId is not int id) return;
        try { await _hub.ReportUpdateStateAsync(id, "updating"); }
        catch { /* ignore */ }
    }
}
