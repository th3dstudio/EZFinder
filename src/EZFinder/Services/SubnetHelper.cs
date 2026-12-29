using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using EZFinder.Models;

namespace EZFinder.Services;

public static class SubnetHelper
{
    public const int MaxScanHosts = 4096;

    public static List<SubnetInterfaceInfo> GetLocalSubnets()
    {
        var results = new List<SubnetInterfaceInfo>();
        var preferred = new List<SubnetInterfaceInfo>();
        var fallback = new List<SubnetInterfaceInfo>();

        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;

                var ipProps = nic.GetIPProperties();
                bool hasGateway = ipProps.GatewayAddresses.Any(g =>
                    g.Address.AddressFamily == AddressFamily.InterNetwork &&
                    !IPAddress.Any.Equals(g.Address));

                foreach (var unicast in ipProps.UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    var bytes = unicast.Address.GetAddressBytes();
                    if (bytes[0] == 127) continue;
                    if (bytes[0] == 169 && bytes[1] == 254) continue;

                    int prefix = unicast.PrefixLength;
                    if (prefix <= 0 || prefix > 32) prefix = 24;
                    if (prefix < 22) prefix = 24; // Default quick-scan window to /24 for large subnets

                    uint ipVal = ToUInt32(unicast.Address);
                    uint mask = prefix == 0 ? 0 : uint.MaxValue << (32 - prefix);
                    var netAddr = FromUInt32(ipVal & mask);
                    var cidr = $"{netAddr}/{prefix}";
                    var info = new SubnetInterfaceInfo($"{nic.Name} ({cidr})", cidr, unicast.Address.ToString());

                    if (hasGateway && !IsVirtualName(nic.Name) && !IsVirtualName(nic.Description))
                        preferred.Add(info);
                    else
                        fallback.Add(info);
                }
            }
        }
        catch
        {
            // Ignore NIC enumeration errors and let user type a CIDR manually.
        }

        results.AddRange(preferred.Count > 0 ? preferred : fallback);
        if (preferred.Count > 0 && fallback.Count > 0)
            results.AddRange(fallback);

        return results.DistinctBy(x => x.Cidr).ToList();
    }

    public static bool TryParseTargetHosts(string input, out List<string> hosts, out string error)
    {
        hosts = new List<string>();
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(input))
        {
            error = "Enter a subnet CIDR (e.g. 192.168.1.0/24) or IP range (e.g. 192.168.1.1-192.168.1.254).";
            return false;
        }

        var trimmed = input.Trim();

        // Range format: start-end
        if (trimmed.Contains('-'))
        {
            var parts = trimmed.Split('-', StringSplitOptions.TrimEntries);
            if (parts.Length != 2 ||
                !IPAddress.TryParse(parts[0], out var startIp) ||
                !IPAddress.TryParse(parts[1], out var endIp) ||
                startIp.AddressFamily != AddressFamily.InterNetwork ||
                endIp.AddressFamily != AddressFamily.InterNetwork)
            {
                error = "Invalid IP range. Use format: 192.168.1.1-192.168.1.254";
                return false;
            }

            uint s = ToUInt32(startIp);
            uint e = ToUInt32(endIp);
            if (e < s) (s, e) = (e, s);

            ulong count = (ulong)(e - s) + 1;
            if (count > MaxScanHosts)
            {
                error = $"Range has {count} hosts, which exceeds the safety cap of {MaxScanHosts}. Use a smaller range or /24.";
                return false;
            }

            for (uint cur = s; ; cur++)
            {
                hosts.Add(FromUInt32(cur).ToString());
                if (cur == e) break;
            }
            return true;
        }

        // CIDR format: a.b.c.d/prefix
        if (trimmed.Contains('/'))
        {
            var parts = trimmed.Split('/', StringSplitOptions.TrimEntries);
            if (parts.Length != 2 ||
                !IPAddress.TryParse(parts[0], out var baseIp) ||
                baseIp.AddressFamily != AddressFamily.InterNetwork ||
                !int.TryParse(parts[1], out int prefix) ||
                prefix < 16 || prefix > 32)
            {
                error = "Invalid CIDR notation. Use /16 through /32 (e.g. 192.168.1.0/24).";
                return false;
            }

            uint mask = prefix == 0 ? 0 : uint.MaxValue << (32 - prefix);
            uint network = ToUInt32(baseIp) & mask;
            uint broadcast = network | ~mask;

            uint first = prefix <= 30 ? network + 1 : network;
            uint last = prefix <= 30 ? broadcast - 1 : broadcast;
            ulong count = (ulong)(last - first) + 1;

            if (count > MaxScanHosts)
            {
                error = $"Subnet /{prefix} has {count} hosts, which exceeds the safety cap of {MaxScanHosts}. Use /20 or smaller.";
                return false;
            }

            for (uint cur = first; ; cur++)
            {
                hosts.Add(FromUInt32(cur).ToString());
                if (cur == last) break;
            }
            return true;
        }

        // Single IP
        if (IPAddress.TryParse(trimmed, out var singleIp) && singleIp.AddressFamily == AddressFamily.InterNetwork)
        {
            hosts.Add(singleIp.ToString());
            return true;
        }

        error = "Invalid input. Use CIDR (192.168.1.0/24), range (192.168.1.1-192.168.1.254), or a single IPv4 address.";
        return false;
    }

    private static bool IsVirtualName(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        var u = text.ToUpperInvariant();
        return u.Contains("VIRTUAL") || u.Contains("HYPER-V") || u.Contains("VMWARE") ||
               u.Contains("VBOX") || u.Contains("DOCKER") || u.Contains("WSL") ||
               u.Contains("TAILSCALE") || u.Contains("WIREGUARD");
    }

    public static uint ToUInt32(IPAddress ip)
    {
        var b = ip.GetAddressBytes();
        return ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
    }

    public static IPAddress FromUInt32(uint value)
        => new([(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value]);
}
