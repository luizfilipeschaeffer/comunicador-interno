namespace ComunicadorInterno.Shared;

public sealed class DiscoveryPacket
{
    public string Service { get; set; } = AppConstants.ServiceName;
    public string InstanceId { get; set; } = "";
    public string DisplayName { get; set; } = "Comunicador Interno";
    public string HttpBaseUrl { get; set; } = "";
    public string SignalRPath { get; set; } = AppConstants.HubPath;
    public int ProtocolVersion { get; set; } = AppConstants.ProtocolVersion;
}
