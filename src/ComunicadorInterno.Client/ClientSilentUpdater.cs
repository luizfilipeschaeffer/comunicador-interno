using ComunicadorInterno.Shared;

namespace ComunicadorInterno.Client;

/// <summary>
/// Tray / hub: update silencioso via Install.exe (share/HTTP → ProgramData).
/// Check voluntário respeita NeedsUpdate; UpdateAvailable (force Admin) sempre aplica.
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

        // Force: refresca Install (UNC/HTTP) + tarefa SYSTEM + TryStart fallback
        SilentInstallUpdate.TryRefreshLocal(_hub.ServerUrl);
        ClientUpdateCheckTask.RunNow(force: true);
        _ = ReportUpdatingAsync();
    }

    public async Task CheckNowAsync()
    {
        try
        {
            if (string.IsNullOrWhiteSpace(_hub.ServerUrl))
                return;
            await ReleaseUpdate.TryQuietUpdateIfNeededAsync(_hub, "client");
        }
        catch { /* silencioso */ }
    }

    private async Task ReportUpdatingAsync()
    {
        var personId = _personId();
        if (personId is not int id) return;
        try { await _hub.ReportUpdateStateAsync(id, "updating"); }
        catch { /* ignore */ }
    }
}
