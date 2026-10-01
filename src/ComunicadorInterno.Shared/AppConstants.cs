namespace ComunicadorInterno.Shared;

public static class AppConstants
{
    public const string ServiceName = "ComunicadorInterno";
    public const int ProtocolVersion = 1;
    public const int DiscoveryPort = 5051;
    public const string AdminSectorName = "ADM";
    public const string HubPath = "/hubs/calls";
    public const string ProbeMagic = "COMUNICADOR_PROBE";

    public static readonly string[] ClientSectors = ["Suporte", "Desenvolvimento"];
    public const string AdminMachineSuffix = "|ADM";

    public static bool IsAllowedClientSector(string? sectorName) =>
        ClientSectors.Any(s => string.Equals(s, sectorName?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Admin e Client na mesma máquina precisam de MachineId distintos
    /// (mesmo MAC físico) — senão um sobrescreve o setor do outro.
    /// </summary>
    public static string MachineIdForRole(string macOrMachineId, bool asAdmin)
    {
        var mac = RawMacFromMachineId(macOrMachineId);
        if (string.IsNullOrWhiteSpace(mac))
            return (macOrMachineId ?? "").Trim().ToUpperInvariant();
        return asAdmin ? mac + AdminMachineSuffix : mac;
    }

    public static string RawMacFromMachineId(string? machineId)
    {
        var key = (machineId ?? "").Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(key))
            return "";
        var pipe = key.IndexOf('|');
        return pipe > 0 ? key[..pipe] : key;
    }
}
