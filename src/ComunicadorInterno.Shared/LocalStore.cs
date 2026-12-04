using System.Text.Json;

namespace ComunicadorInterno.Shared;

public sealed class LocalIdentity
{
    public string MachineId { get; set; } = "";
    public int? PersonId { get; set; }
    public string? FullName { get; set; }
    public string? SectorName { get; set; }
    public string? PreferredInstanceId { get; set; }
    public string? ManualServerUrl { get; set; }
    public bool StartWithWindows { get; set; } = true;
    /// <summary>Admin: mostrar IP/hostname nos cards (padrão off).</summary>
    public bool ShowEquipmentOnGrid { get; set; }
    /// <summary>Admin: mostrar versão do client nos cards (padrão off).</summary>
    public bool ShowClientVersionOnGrid { get; set; }
    /// <summary>Admin: mostrar ramal nos cards (padrão off).</summary>
    public bool ShowExtensionOnGrid { get; set; }
    /// <summary>True após install/seed — permite reativar pessoa removida no servidor.</summary>
    public bool PendingReassociate { get; set; }
    /// <summary>Gestor do time — recebe escalação se o colaborador não responder em 5s.</summary>
    public bool IsManager { get; set; }
    public string? LastIpAddress { get; set; }
    public string? HostName { get; set; }
    /// <summary>Windows MachineGuid — identidade estável além do MAC.</summary>
    public string? MachineGuid { get; set; }
}

public static class LocalStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static string GetFolder(string appName)
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "ComunicadorInterno",
            appName);
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static LocalIdentity Load(string appName)
    {
        var path = Path.Combine(GetFolder(appName), "identity.json");
        LocalIdentity identity;
        if (!File.Exists(path))
        {
            identity = new LocalIdentity();
        }
        else
        {
            try
            {
                var json = File.ReadAllText(path);
                identity = JsonSerializer.Deserialize<LocalIdentity>(json, JsonOptions) ?? new LocalIdentity();
            }
            catch
            {
                identity = new LocalIdentity();
            }
        }

        EnsureHardwareIdentity(identity);
        Save(appName, identity);
        return identity;
    }

    public static void Save(string appName, LocalIdentity identity)
    {
        EnsureHardwareIdentity(identity);
        var path = Path.Combine(GetFolder(appName), "identity.json");
        File.WriteAllText(path, JsonSerializer.Serialize(identity, JsonOptions));
    }

    /// <summary>Garante MachineId=MAC atual (sempre sobrescreve) e atualiza IP/hostname/guid.</summary>
    public static void EnsureHardwareIdentity(LocalIdentity identity)
    {
        var hw = HardwareId.Get();
        // Sempre MAC da máquina atual — evita identity copiada de imagem/outro PC
        identity.MachineId = hw.MacAddress;
        identity.LastIpAddress = hw.IpAddress ?? identity.LastIpAddress;
        identity.HostName = hw.HostName;
        if (!string.IsNullOrWhiteSpace(hw.MachineGuid))
            identity.MachineGuid = hw.MachineGuid;
    }
}
