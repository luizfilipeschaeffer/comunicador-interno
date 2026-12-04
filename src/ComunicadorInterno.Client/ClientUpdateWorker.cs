using ComunicadorInterno.Shared;

namespace ComunicadorInterno.Client;

/// <summary>
/// --check-update: gate GetRelease + Install HTTPS (sem UI).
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
                return SilentInstallUpdate.TryStart("client") ? 0 : 1;

            var hub = new HubClient();
            hub.UseHttpBaseUrl(url);
            var started = ReleaseUpdate.TryQuietUpdateIfNeededAsync(hub, "client")
                .GetAwaiter().GetResult();
            if (started)
                return 0;

            try
            {
                var release = hub.GetReleaseAsync("client").GetAwaiter().GetResult();
                if (ReleaseUpdate.LocalNeedsUpdate(release))
                    return SilentInstallUpdate.TryStart(
                        "client",
                        hintPackagePath: release?.PackagePath,
                        serverUrl: url) ? 0 : 1;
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
