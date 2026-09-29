using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace ComunicadorInterno.Shared;

public sealed class LanDiscoveryListener : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly UdpClient _udp;
    private readonly CancellationTokenSource _cts = new();
    private readonly Dictionary<string, (DiscoveryPacket Packet, DateTimeOffset Seen)> _seen = new();
    private readonly object _gate = new();

    public event Action<IReadOnlyList<DiscoveryPacket>>? ServersChanged;

    public LanDiscoveryListener()
    {
        _udp = new UdpClient();
        _udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        _udp.Client.Bind(new IPEndPoint(IPAddress.Any, AppConstants.DiscoveryPort));
        _ = Task.Run(ReceiveLoopAsync);
        _ = Task.Run(ExpiryLoopAsync);
        SendProbe();
    }

    public IReadOnlyList<DiscoveryPacket> CurrentServers
    {
        get
        {
            lock (_gate)
                return _seen.Values.Select(v => v.Packet).OrderBy(p => p.DisplayName).ToList();
        }
    }

    public void SendProbe()
    {
        var data = Encoding.UTF8.GetBytes(AppConstants.ProbeMagic);
        try
        {
            using var sender = new UdpClient { EnableBroadcast = true };
            sender.Send(data, data.Length, new IPEndPoint(IPAddress.Broadcast, AppConstants.DiscoveryPort));
        }
        catch
        {
            // LAN may block broadcast; beacons still arrive when possible.
        }

        // Docker Desktop: relay no host responde em unicast localhost
        try
        {
            using var local = new UdpClient();
            local.Send(data, data.Length, new IPEndPoint(IPAddress.Loopback, AppConstants.DiscoveryPort));
        }
        catch
        {
            // ignore
        }
    }

    private async Task ReceiveLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                var result = await _udp.ReceiveAsync(_cts.Token);
                var text = Encoding.UTF8.GetString(result.Buffer);
                if (text == AppConstants.ProbeMagic)
                    continue;

                var packet = JsonSerializer.Deserialize<DiscoveryPacket>(text, JsonOptions);
                if (packet is null
                    || !string.Equals(packet.Service, AppConstants.ServiceName, StringComparison.Ordinal)
                    || packet.ProtocolVersion != AppConstants.ProtocolVersion
                    || string.IsNullOrWhiteSpace(packet.InstanceId)
                    || string.IsNullOrWhiteSpace(packet.HttpBaseUrl))
                    continue;

                bool changed;
                lock (_gate)
                {
                    changed = !_seen.TryGetValue(packet.InstanceId, out var existing)
                              || existing.Packet.HttpBaseUrl != packet.HttpBaseUrl
                              || existing.Packet.DisplayName != packet.DisplayName;
                    _seen[packet.InstanceId] = (packet, DateTimeOffset.UtcNow);
                }

                if (changed)
                    RaiseChanged();
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // keep listening
            }
        }
    }

    private async Task ExpiryLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(2000, _cts.Token);
                var cutoff = DateTimeOffset.UtcNow.AddSeconds(-8);
                bool changed;
                lock (_gate)
                {
                    var stale = _seen.Where(kv => kv.Value.Seen < cutoff).Select(kv => kv.Key).ToList();
                    changed = stale.Count > 0;
                    foreach (var key in stale)
                        _seen.Remove(key);
                }

                if (changed)
                    RaiseChanged();
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private void RaiseChanged()
    {
        IReadOnlyList<DiscoveryPacket> snapshot;
        lock (_gate)
            snapshot = _seen.Values.Select(v => v.Packet).OrderBy(p => p.DisplayName).ToList();
        ServersChanged?.Invoke(snapshot);
    }

    public void Dispose()
    {
        _cts.Cancel();
        _udp.Dispose();
        _cts.Dispose();
    }
}
