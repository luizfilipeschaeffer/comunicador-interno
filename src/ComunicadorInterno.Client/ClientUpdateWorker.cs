using ComunicadorInterno.Shared;

namespace ComunicadorInterno.Client;

/// <summary>
/// --check-update: gate GetRelease + Install UNC (sem UI).
/// </summary>
internal static class ClientUpdateWorker
{
    public static int Run(bool force)
    {
        try
        {
            if (force)
                return SilentInstallUpdate.TryStart("client") ? 0 : 1;

            var url = ResolveServerUrl();
            if (string.IsNullOrWhiteSpace(url))
            {
                // Sem URL conhecida: ainda refresca Install do share (melhor que no-op)
                return SilentInstallUpdate.TryStart("client") ? 0 : 1;
            }

            var hub = new HubClient();
            hub.UseHttpBaseUrl(url);
            // true = disparou update; false = já atualizado ou falha engolida no gate
            var started = ReleaseUpdate.TryQuietUpdateIfNeededAsync(hub, "client")
                .GetAwaiter().GetResult();
            if (started)
                return 0;

            // Se release pede update mas TryStart falhou (Install ausente), tenta refresh HTTP puro
            try
            {
                var release = hub.GetReleaseAsync("client").GetAwaiter().GetResult();
                if (ReleaseUpdate.LocalNeedsUpdate(release))
                    return SilentInstallUpdate.TryStart("client", serverUrl: url) ? 0 : 1;
            }
            catch { /* ignore */ }

            return 0;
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
