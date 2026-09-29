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

    public static bool IsAllowedClientSector(string? sectorName) =>
        ClientSectors.Any(s => string.Equals(s, sectorName?.Trim(), StringComparison.OrdinalIgnoreCase));
}
