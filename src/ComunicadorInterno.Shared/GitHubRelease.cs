using System.Text.Json;

namespace ComunicadorInterno.Shared;

/// <summary>Consulta releases públicos do GitHub (sem token).</summary>
public static class GitHubRelease
{
    /// <param name="Sha256">Digest do asset (GitHub "digest": "sha256:…"), quando disponível.</param>
    public sealed record LatestInfo(string Version, string Tag, string InstallDownloadUrl, string? Sha256 = null);

    public static async Task<LatestInfo?> TryGetLatestAsync(CancellationToken ct = default)
    {
        try
        {
            var repo = SilentInstallUpdate.GitHubRepo;
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("ComunicadorInterno");
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");

            using var resp = await http.GetAsync(
                $"https://api.github.com/repos/{repo}/releases/latest", ct);
            if (!resp.IsSuccessStatusCode)
                return null;

            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            var root = doc.RootElement;
            var tag = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(tag))
                return null;

            var version = tag.Trim();
            if (version.StartsWith('v') || version.StartsWith('V'))
                version = version[1..];

            var assetName = SilentInstallUpdate.ReleaseAssetName;
            var downloadUrl = SilentInstallUpdate.LatestReleaseDownloadUrl;
            string? sha256 = null;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    var name = asset.TryGetProperty("name", out var n) ? n.GetString() : null;
                    if (!string.Equals(name, assetName, StringComparison.OrdinalIgnoreCase))
                        continue;
                    var url = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(url))
                    {
                        downloadUrl = url.Trim();
                        var digest = asset.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String
                            ? d.GetString()
                            : null;
                        if (!string.IsNullOrWhiteSpace(digest)
                            && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                            sha256 = digest["sha256:".Length..].Trim().ToUpperInvariant();
                        break;
                    }
                }
            }

            return new LatestInfo(version, tag.Trim(), downloadUrl, sha256);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>True se o latest do GitHub for mais novo que a versão local.</summary>
    public static bool LocalNeedsUpdate(LatestInfo? latest, string? localVersion = null)
    {
        if (latest is null)
            return false;
        return AppVersion.IsNewer(latest.Version, localVersion ?? AppVersion.Current);
    }
}
