using System.Diagnostics;
using System.Text.Json;
using ComunicadorInterno.Shared;

// ponytail: smoke check for discovery contract; run: dotnet run --project tools/DiscoveryCheck
var packet = new DiscoveryPacket
{
    InstanceId = "abc",
    DisplayName = "ComunicadorInterno",
    HttpBaseUrl = "http://192.168.1.10:5050"
};
var json = JsonSerializer.Serialize(packet);
var back = JsonSerializer.Deserialize<DiscoveryPacket>(json);
Debug.Assert(back is not null);
Debug.Assert(back.Service == AppConstants.ServiceName);
Debug.Assert(back.HttpBaseUrl == packet.HttpBaseUrl);
Debug.Assert(back.ProtocolVersion == AppConstants.ProtocolVersion);
Console.WriteLine("DiscoveryPacket OK");
