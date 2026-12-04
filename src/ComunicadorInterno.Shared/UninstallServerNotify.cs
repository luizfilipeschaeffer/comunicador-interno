namespace ComunicadorInterno.Shared;

/// <summary>
/// Best-effort: avisa o servidor para soft-delete da Person antes do wipe local.
/// Sem rede / servidor offline — caller segue a desinstalação local.
/// </summary>
public static class UninstallServerNotify
{
    public static void TryNotify(string appName, bool asAdmin)
    {
        try
        {
            NotifyAsync(appName, asAdmin).GetAwaiter().GetResult();
        }
        catch
        {
            // Sem rede / servidor offline: desinstalação local segue
        }
    }

    public static async Task NotifyAsync(string appName, bool asAdmin, CancellationToken ct = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        var token = timeout.Token;

        var identity = LocalStore.Load(appName);
        using var discovery = new LanDiscoveryListener();
        var url = await ServerLocator.ResolveAsync(discovery, identity, attempts: 8, token);
        if (string.IsNullOrWhiteSpace(url))
            return;

        await using var hub = new HubClient();
        await hub.ConnectAsync(url, token);

        var machineId = AppConstants.MachineIdForRole(identity.MachineId, asAdmin);
        if (identity.PersonId is int id)
        {
            await hub.ReportUpdateStateAsync(id, "uninstalled", token);
            return;
        }

        var known = await hub.FindByMachineAsync(machineId, identity.MachineGuid, token);
        if (known is not null)
            await hub.ReportUpdateStateAsync(known.Id, "uninstalled", token);
        else
            await hub.ReportClientUninstalledAsync(machineId, token);
    }
}
