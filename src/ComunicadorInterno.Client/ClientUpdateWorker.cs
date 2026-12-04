using ComunicadorInterno.Shared;

namespace ComunicadorInterno.Client;

/// <summary>
/// --check-update: compara com GitHub Releases + Install HTTPS (sem UI).
/// </summary>
internal static class ClientUpdateWorker
{
    public static int Run(bool force)
    {
        try
        {
            if (force)
                return SilentInstallUpdate.TryStart("client") ? 0 : 1;

            HubClient? hub = null;
            var url = ResolveServerUrl();
            if (!string.IsNullOrWhiteSpace(url))
            {
                hub = new HubClient();
                hub.UseHttpBaseUrl(url);
            }

            _ = ReleaseUpdate.TryQuietUpdateIfNeededAsync(hub, "client").GetAwaiter().GetResult();
            return 0; // já atualizado, update disparado, ou falha engolida no gate
        }
        catch
        {
            return 1;
        }
    }

    private static string? ResolveServerUrl()
    {
        try
        {
            var machine = MachineIdentityStore.Load();
            if (!string.IsNullOrWhiteSpace(machine.ManualServerUrl))
                return machine.ManualServerUrl.TrimEnd('/');
        }
        catch { /* ignore */ }

        try
        {
            var user = LocalStore.Load("Client");
            if (!string.IsNullOrWhiteSpace(user.ManualServerUrl))
                return user.ManualServerUrl.TrimEnd('/');
        }
        catch { /* ignore */ }

        var env = Environment.GetEnvironmentVariable("COMUNICADOR_ADVERTISE_URL");
        if (!string.IsNullOrWhiteSpace(env))
            return env.TrimEnd('/');

        return "http://192.168.60.162:5050";
    }
}
