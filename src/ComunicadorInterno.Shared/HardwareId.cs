using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace ComunicadorInterno.Shared;

public sealed record HardwareInfo(
    string MacAddress,
    string? IpAddress,
    string HostName,
    string? MachineGuid = null);

public static class HardwareId
{
    /// <summary>Npcpcap / Microsoft Loopback — igual em todo PC com Wireshark/Npcpcap.</summary>
    public const string NpcapLoopbackMac = "02004C4F4F50";

    private static readonly HashSet<string> KnownBadMacs = new(StringComparer.OrdinalIgnoreCase)
    {
        NpcapLoopbackMac,
    };

    private static readonly string[] BadDescriptionParts =
    [
        "loopback", "npcap", "wireshark", "tap-windows", "tap-win32", "tap-win64",
        "vpn", "virtualbox", "vmware", "hyper-v", "vethernet", "docker", "wsl",
        "bluetooth", "pseudo-interface", "isatap", "teredo",
    ];

    /// <summary>MAC (12 hex) + IPv4 da NIC física + hostname + MachineGuid (Windows).</summary>
    public static HardwareInfo Get()
    {
        var hostName = Environment.MachineName;
        var machineGuid = TryGetMachineGuid();

        foreach (var nic in RankedInterfaces())
        {
            var mac = FormatMac(nic.GetPhysicalAddress());
            if (mac is null || IsUnstableMac(mac))
                continue;
            var ip = FirstIpv4(nic);
            return new HardwareInfo(mac, ip, hostName, machineGuid);
        }

        // Sem NIC física usável: chave estável por MachineGuid (não hostname|ip — colide em VPN).
        var fallbackIp = NetworkInterface.GetAllNetworkInterfaces()
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(u => u.Address)
            .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a))
            ?.ToString();

        var seed = !string.IsNullOrWhiteSpace(machineGuid)
            ? "guid:" + machineGuid
            : "host:" + hostName + "|" + (fallbackIp ?? "");
        var pseudo = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(seed)))[..12];
        return new HardwareInfo(pseudo, fallbackIp, hostName, machineGuid);
    }

    public static bool IsMacMachineId(string? machineId)
    {
        if (string.IsNullOrWhiteSpace(machineId))
            return false;
        var s = machineId.Trim();
        return s.Length == 12 && s.All(Uri.IsHexDigit);
    }

    /// <summary>MAC de loopback/Npcpcap ou locally-administered sem NIC física preferível.</summary>
    public static bool IsUnstableMac(string? macOrMachineId)
    {
        var mac = AppConstants.RawMacFromMachineId(macOrMachineId);
        if (string.IsNullOrWhiteSpace(mac) || mac.Length != 12 || !mac.All(Uri.IsHexDigit))
            return false;
        if (KnownBadMacs.Contains(mac))
            return true;
        return false;
    }

    public static bool IsLocallyAdministeredMac(string? macOrMachineId)
    {
        var mac = AppConstants.RawMacFromMachineId(macOrMachineId);
        if (string.IsNullOrWhiteSpace(mac) || mac.Length < 2 || !mac.All(Uri.IsHexDigit))
            return false;
        var first = Convert.ToByte(mac[..2], 16);
        return (first & 0x02) != 0;
    }

    public static void SelfCheck()
    {
        if (!IsUnstableMac(NpcapLoopbackMac))
            throw new InvalidOperationException("HardwareId: Npcap loopback deve ser unstable.");
        if (!IsUnstableMac(NpcapLoopbackMac + AppConstants.AdminMachineSuffix))
            throw new InvalidOperationException("HardwareId: Npcap|ADM deve ser unstable.");
        if (IsUnstableMac("00E04C6804D2"))
            throw new InvalidOperationException("HardwareId: MAC Realtek físico não é unstable.");
        if (!IsLocallyAdministeredMac(NpcapLoopbackMac))
            throw new InvalidOperationException("HardwareId: 02… deve ser locally-administered.");
        if (IsLocallyAdministeredMac("00E04C6804D2"))
            throw new InvalidOperationException("HardwareId: 00… não deve ser locally-administered.");
        if (IsUsableDescription("Npcpcap Loopback Adapter"))
            throw new InvalidOperationException("HardwareId: Npcap description deve ser rejeitada.");
        if (!IsUsableDescription("Realtek PCIe GbE Family Controller"))
            throw new InvalidOperationException("HardwareId: Realtek description deve ser aceita.");
    }

    private static IEnumerable<NetworkInterface> RankedInterfaces()
    {
        return NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up)
            .Where(n => n.NetworkInterfaceType is NetworkInterfaceType.Ethernet
                or NetworkInterfaceType.Wireless80211
                or NetworkInterfaceType.GigabitEthernet)
            .Where(n => n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .Where(n => IsUsableDescription(n.Description + " " + n.Name))
            .OrderByDescending(n =>
            {
                var mac = FormatMac(n.GetPhysicalAddress());
                return mac is not null && !IsLocallyAdministeredMac(mac);
            })
            .ThenByDescending(n => FirstIpv4(n) is not null)
            .ThenBy(n => n.NetworkInterfaceType == NetworkInterfaceType.Ethernet
                || n.NetworkInterfaceType == NetworkInterfaceType.GigabitEthernet ? 0 : 1);
    }

    internal static bool IsUsableDescription(string descriptionAndName)
    {
        var desc = descriptionAndName.ToLowerInvariant();
        return BadDescriptionParts.All(b => !desc.Contains(b, StringComparison.Ordinal));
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

    private static string? TryGetMachineGuid()
    {
        if (!OperatingSystem.IsWindows())
            return null;
        try
        {
            return ReadMachineGuidWindows();
        }
        catch
        {
            return null;
        }
    }

    [SupportedOSPlatform("windows")]
    private static string? ReadMachineGuidWindows()
    {
        using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
            @"SOFTWARE\Microsoft\Cryptography");
        var value = key?.GetValue("MachineGuid")?.ToString()?.Trim();
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }
}
