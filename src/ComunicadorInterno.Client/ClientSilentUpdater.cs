using System.IO;
using ComunicadorInterno.Shared;

namespace ComunicadorInterno.Client;

/// <summary>
/// Tray / hub: update silencioso.
/// Mid/new: Install.exe (UNC/HTTP → quiet update).
/// Legado (pré-SilentInstall): PackagePath = Client.exe no share → pending+apply.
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

        // 1) Caminho atual (Install quiet) — mid/new
        SilentInstallUpdate.TryRefreshLocal(_hub.ServerUrl);
        var quiet = SilentInstallUpdate.TryStart("client", update.PackagePath, _hub.ServerUrl);
        ClientUpdateCheckTask.RunNow(force: true);

        // 2) Ponte legado: se quiet não subiu, aplica Client.exe do PackagePath (frota antiga)
        if (!quiet)
            TryLegacyShareClientApply(update);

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

            // Voluntário: se ainda desatualizado e release aponta Client.exe, usa ponte legado
            var release = await _hub.GetReleaseAsync("client");
            if (release is null || !ReleaseUpdate.LocalNeedsUpdate(release))
                return;
            TryLegacyShareClientApply(new UpdateAvailableDto(
                release.App, release.Version, release.PackagePath, release.PackageSha256));
        }
        catch { /* silencioso */ }
    }

    /// <summary>
    /// Compat com ClientSilentUpdater antigo: copia PackagePath (Client.exe) → incoming + apply.
    /// Ignora se PackagePath for Install.exe (caminho mid/new).
    /// </summary>
    internal static bool TryLegacyShareClientApply(UpdateAvailableDto update)
    {
        try
        {
            var source = update.PackagePath?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(source))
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
