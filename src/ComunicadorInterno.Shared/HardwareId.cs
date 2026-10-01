using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace ComunicadorInterno.Shared;

public sealed record HardwareInfo(string MacAddress, string? IpAddress, string HostName);

public static class HardwareId
{
    /// <summary>MAC (12 hex) + IPv4 da NIC principal + hostname.</summary>
    public static HardwareInfo Get()
    {
        var hostName = Environment.MachineName;
        foreach (var nic in RankedInterfaces())
        {
            var mac = FormatMac(nic.GetPhysicalAddress());
            if (mac is null)
                continue;
            var ip = FirstIpv4(nic);
            return new HardwareInfo(mac, ip, hostName);
        }

        // Fallback: qualquer IPv4 da máquina + MAC vazio → gera pseudo estável pelo hostname
        var fallbackIp = NetworkInterface.GetAllNetworkInterfaces()
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(u => u.Address)
            .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a))
            ?.ToString();

        var pseudo = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(hostName + "|" + (fallbackIp ?? ""))))[..12];
        return new HardwareInfo(pseudo, fallbackIp, hostName);
    }

    public static bool IsMacMachineId(string? machineId)
    {
        if (string.IsNullOrWhiteSpace(machineId))
            return false;
        var s = machineId.Trim();
        return s.Length == 12 && s.All(Uri.IsHexDigit);
    }

    private static IEnumerable<NetworkInterface> RankedInterfaces()
    {
        return NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up)
            .Where(n => n.NetworkInterfaceType is NetworkInterfaceType.Ethernet
                or NetworkInterfaceType.Wireless80211
                or NetworkInterfaceType.GigabitEthernet)
            .Where(n => n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .OrderByDescending(n => FirstIpv4(n) is not null)
            .ThenBy(n => n.NetworkInterfaceType == NetworkInterfaceType.Ethernet ? 0 : 1);
    }

    private static string? FormatMac(PhysicalAddress address)
    {
        var bytes = address.GetAddressBytes();
        if (bytes.Length != 6)
            return null;
        if (bytes.All(b => b == 0))
            return null;
        return Convert.ToHexString(bytes);
    }

    private static string? FirstIpv4(NetworkInterface nic)
    {
        foreach (var uni in nic.GetIPProperties().UnicastAddresses)
        {
            var a = uni.Address;
            if (a.AddressFamily != AddressFamily.InterNetwork)
                continue;
            if (IPAddress.IsLoopback(a))
                continue;
            if (a.GetAddressBytes()[0] == 169) // link-local APIPA
                continue;
            return a.ToString();
        }

        return null;
    }
}
