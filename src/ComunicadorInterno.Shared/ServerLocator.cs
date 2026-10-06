namespace ComunicadorInterno.Shared;

public static class ServerLocator
{
    /// <summary>Fallback quando o beacon UDP (5051) não chega na estação — HTTP 5050 costuma funcionar.</summary>
    public const string DefaultLanServerUrl = "http://192.168.60.162:5050";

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

        foreach (var candidate in FallbackUrls())
        {
            if (await IsHealthyAsync(candidate, ct))
                return candidate;
        }

        return null;
    }

    private static IEnumerable<string> FallbackUrls()
    {
        var env = Environment.GetEnvironmentVariable("COMUNICADOR_SERVER_URL")
                  ?? Environment.GetEnvironmentVariable("COMUNICADOR_ADVERTISE_URL");
        if (!string.IsNullOrWhiteSpace(env))
            yield return env.Trim().TrimEnd('/');

        yield return DefaultLanServerUrl;
        yield return "http://127.0.0.1:5050";
        yield return "http://localhost:5050";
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
