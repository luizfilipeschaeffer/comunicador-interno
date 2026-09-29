namespace ComunicadorInterno.Shared;

public static class ServerLocator
{
    public static async Task<string?> ResolveAsync(
        LanDiscoveryListener discovery,
        LocalIdentity identity,
        int attempts = 10,
        CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(identity.ManualServerUrl))
            return identity.ManualServerUrl.TrimEnd('/');

        for (var i = 0; i < attempts; i++)
        {
            ct.ThrowIfCancellationRequested();
            var servers = discovery.CurrentServers;
            if (servers.Count > 0)
            {
                var preferred = servers.FirstOrDefault(s => s.InstanceId == identity.PreferredInstanceId)
                                ?? servers[0];
                identity.PreferredInstanceId = preferred.InstanceId;
                return preferred.HttpBaseUrl.TrimEnd('/');
            }

            discovery.SendProbe();
            await Task.Delay(500, ct);
        }

        // Fallback: servidor Docker na mesma máquina
        foreach (var candidate in new[] { "http://127.0.0.1:5050", "http://localhost:5050" })
        {
            if (await IsHealthyAsync(candidate, ct))
                return candidate;
        }

        return null;
    }

    public static async Task<bool> IsHealthyAsync(string baseUrl, CancellationToken ct = default)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            using var response = await http.GetAsync(baseUrl.TrimEnd('/') + "/health", ct);
            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }
}
