using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using ComunicadorInterno.Shared;

namespace ComunicadorInterno.Server.Services;

public sealed class LanDiscoveryBeacon : BackgroundService
{
    private readonly ILogger<LanDiscoveryBeacon> _logger;
    private readonly DiscoveryPacket _packet;
    private readonly byte[] _payload;
    private readonly bool _disabled;

    public LanDiscoveryBeacon(ILogger<LanDiscoveryBeacon> logger, IConfiguration config)
    {
        _logger = logger;

        var advertiseUrl = config["COMUNICADOR_ADVERTISE_URL"]
                           ?? config["AdvertiseUrl"]
                           ?? "http://127.0.0.1:5050";
        var instanceId = config["COMUNICADOR_INSTANCE_ID"]
                         ?? config["InstanceId"]
                         ?? Guid.NewGuid().ToString("N");
        var displayName = config["COMUNICADOR_DISPLAY_NAME"]
                          ?? config["DisplayName"]
                          ?? "Comunicador Interno";
        var disable = config["COMUNICADOR_DISABLE_BEACON"] ?? config["DisableBeacon"] ?? "";
        _disabled = disable is "1" or "true" or "TRUE" or "True";

        _packet = new DiscoveryPacket
        {
            InstanceId = instanceId,
            DisplayName = displayName,
            HttpBaseUrl = advertiseUrl.TrimEnd('/'),
            SignalRPath = AppConstants.HubPath,
            ProtocolVersion = AppConstants.ProtocolVersion
        };
        _payload = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(_packet));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_disabled)
        {
            _logger.LogInformation(
                "Beacon UDP desativado (COMUNICADOR_DISABLE_BEACON). Use o DiscoveryRelay no host. URL={Url}",
                _packet.HttpBaseUrl);
            return;
        }

        var port = AppConstants.DiscoveryPort;
        using var udp = new UdpClient();
        udp.EnableBroadcast = true;
        udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        try
        {
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, port));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not bind UDP {Port}; beacon send-only mode", port);
        }

        _logger.LogInformation(
            "LAN discovery beacon active. Advertising {Url} as {Name} ({Id})",
            _packet.HttpBaseUrl, _packet.DisplayName, _packet.InstanceId);

        var receiveTask = Task.Run(() => ReceiveProbesAsync(udp, stoppingToken), stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await udp.SendAsync(_payload, _payload.Length, new IPEndPoint(IPAddress.Broadcast, port));
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Beacon send failed");
            }

            try
            {
                await Task.Delay(2000, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        await receiveTask;
    }

    private async Task ReceiveProbesAsync(UdpClient udp, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var result = await udp.ReceiveAsync(ct);
                var text = Encoding.UTF8.GetString(result.Buffer);
                if (text != AppConstants.ProbeMagic)
                    continue;

                await udp.SendAsync(_payload, _payload.Length, result.RemoteEndPoint);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Probe receive failed");
            }
        }
    }
}
