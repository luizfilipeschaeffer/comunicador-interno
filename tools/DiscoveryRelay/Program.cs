using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using ComunicadorInterno.Shared;

var advertiseUrl = Environment.GetEnvironmentVariable("COMUNICADOR_ADVERTISE_URL")
                   ?? args.ElementAtOrDefault(0)
                   ?? "http://127.0.0.1:5050";
var displayName = Environment.GetEnvironmentVariable("COMUNICADOR_DISPLAY_NAME")
                  ?? "Comunicador Interno";
var instanceId = Environment.GetEnvironmentVariable("COMUNICADOR_INSTANCE_ID")
                 ?? "comunicador-1";

var packet = new DiscoveryPacket
{
    InstanceId = instanceId,
    DisplayName = displayName,
    HttpBaseUrl = advertiseUrl.TrimEnd('/'),
    SignalRPath = AppConstants.HubPath,
    ProtocolVersion = AppConstants.ProtocolVersion
};
var payload = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(packet));
var port = AppConstants.DiscoveryPort;

using var udp = new UdpClient();
udp.EnableBroadcast = true;
udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
udp.Client.Bind(new IPEndPoint(IPAddress.Any, port));

Console.WriteLine($"Discovery relay ativo na porta UDP {port}");
Console.WriteLine($"Anunciando {packet.HttpBaseUrl} ({packet.DisplayName})");
Console.WriteLine("Ctrl+C para encerrar.");

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

var receive = Task.Run(async () =>
{
    while (!cts.IsCancellationRequested)
    {
        try
        {
            var result = await udp.ReceiveAsync(cts.Token);
            var text = Encoding.UTF8.GetString(result.Buffer);
            if (text == AppConstants.ProbeMagic)
                await udp.SendAsync(payload, payload.Length, result.RemoteEndPoint);
        }
        catch (OperationCanceledException) { break; }
        catch { /* keep going */ }
    }
}, cts.Token);

while (!cts.IsCancellationRequested)
{
    try
    {
        await udp.SendAsync(payload, payload.Length, new IPEndPoint(IPAddress.Broadcast, port));
    }
    catch (Exception ex)
    {
        Console.WriteLine("Falha ao enviar beacon: " + ex.Message);
    }

    try { await Task.Delay(2000, cts.Token); }
    catch (OperationCanceledException) { break; }
}

await receive;
