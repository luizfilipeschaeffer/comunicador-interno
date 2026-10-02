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
    /// True se o .exe local precisa ser substituído pelo pacote.
    /// Prioriza versão: se já está na mesma (ou mais nova), NÃO atualiza —
    /// evita pedir update em loop quando o SHA diverge após instalar a versão certa.
    /// </summary>
    public static bool NeedsUpdate(
        string? releaseSha256,
        string? releaseVersion,
        string? localExePath,
        string? localVersion)
    {
        if (string.IsNullOrWhiteSpace(localExePath) || !File.Exists(localExePath))
            return false;

        // Já na versão do release (ou mais nova) → ok, independente do SHA
        if (!AppVersion.IsNewer(releaseVersion, localVersion))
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
                return true;
            }
        }

        return true;
    }
}
