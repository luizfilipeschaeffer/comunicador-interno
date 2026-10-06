using System.IO;
using System.Text.Json;
using ComunicadorInterno.Shared;

namespace ComunicadorInterno.Client;

/// <summary>
/// Identidade em ProgramData (visível ao serviço SYSTEM e ao agente do usuário).
/// </summary>
internal static class MachineIdentityStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static string IdentityPath =>
        Path.Combine(ClientServiceConstants.InstallDir, "identity.json");

    public static LocalIdentity Load()
    {
        ClientServiceConstants.EnsureInstallDirAcl();
        LocalIdentity identity;
        if (!File.Exists(IdentityPath))
        {
            identity = new LocalIdentity();
            TryApplySeed(identity);
        }
        else
        {
            try
            {
                var json = File.ReadAllText(IdentityPath);
                identity = JsonSerializer.Deserialize<LocalIdentity>(json, JsonOptions) ?? new LocalIdentity();
            }
            catch
            {
                identity = new LocalIdentity();
            }

            if (string.IsNullOrWhiteSpace(identity.FullName) || string.IsNullOrWhiteSpace(identity.SectorName))
                TryApplySeed(identity);
        }

        LocalStore.EnsureHardwareIdentity(identity);
        return identity;
    }

    public static void Save(LocalIdentity identity)
    {
        ClientServiceConstants.EnsureInstallDirAcl();
        LocalStore.EnsureHardwareIdentity(identity);
        File.WriteAllText(IdentityPath, JsonSerializer.Serialize(identity, JsonOptions));
    }

    /// <summary>Espelha a identidade do usuário (Roaming) para ProgramData.</summary>
    public static void MirrorFrom(LocalIdentity identity)
    {
        try
        {
            Save(identity);
        }
        catch
        {
            // ACL / disco — best-effort
        }
    }

    private static void TryApplySeed(LocalIdentity identity)
    {
        try
        {
            var seedPath = ClientServiceConstants.SeedIdentityPath;
            if (!File.Exists(seedPath)) return;
            var json = File.ReadAllText(seedPath);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var name = root.TryGetProperty("FullName", out var n) ? n.GetString() : null;
            var sector = root.TryGetProperty("SectorName", out var s) ? s.GetString() : null;
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(sector))
                return;
            if (!AppConstants.IsAllowedClientSector(sector))
                return;

            identity.FullName = name.Trim();
            identity.SectorName = sector.Trim();
            if (root.TryGetProperty("Reassociate", out var re) && re.ValueKind is JsonValueKind.True)
                identity.PendingReassociate = true;
            if (root.TryGetProperty("IsManager", out var mgr))
                identity.IsManager = mgr.ValueKind is JsonValueKind.True;
        }
        catch
        {
            // seed best-effort
        }
    }
}
