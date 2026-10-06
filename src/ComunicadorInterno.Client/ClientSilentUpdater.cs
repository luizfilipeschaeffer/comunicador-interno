using ComunicadorInterno.Shared;

namespace ComunicadorInterno.Client;

/// <summary>
/// Tray / hub: dispara Install.exe --quiet --update --app client (sem UI).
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
        SilentInstallUpdate.TryStart("client", update.PackagePath);
        _ = ReportUpdatingAsync();
    }

    public Task CheckNowAsync()
    {
        SilentInstallUpdate.TryStart("client");
        return Task.CompletedTask;
    }

    private async Task ReportUpdatingAsync()
    {
        var personId = _personId();
        if (personId is not int id) return;
        try { await _hub.ReportUpdateStateAsync(id, "updating"); }
        catch { /* ignore */ }
    }
}
