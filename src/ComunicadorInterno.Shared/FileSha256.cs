using System.Security.Cryptography;

namespace ComunicadorInterno.Shared;

public static class FileSha256
{
    public static string ComputeFile(string path)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var hash = SHA256.HashData(stream);
        return Convert.ToHexString(hash);
    }

    /// <summary>
    /// True se o .exe local precisa ser substituído pelo pacote (SHA diferente).
    /// Se o release não tiver SHA, cai no comparativo de versão.
    /// </summary>
    public static bool NeedsUpdate(
        string? releaseSha256,
        string? releaseVersion,
        string? localExePath,
        string? localVersion)
    {
        if (string.IsNullOrWhiteSpace(localExePath) || !File.Exists(localExePath))
            return false;

        if (!string.IsNullOrWhiteSpace(releaseSha256))
        {
            try
            {
                var local = ComputeFile(localExePath);
                return !string.Equals(local, releaseSha256.Trim(), StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return AppVersion.IsNewer(releaseVersion, localVersion);
            }
        }

        return AppVersion.IsNewer(releaseVersion, localVersion);
    }
}
