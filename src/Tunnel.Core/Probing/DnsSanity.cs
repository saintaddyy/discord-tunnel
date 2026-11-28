using System.Net;
using System.Net.Sockets;

namespace Tunnel.Core.Probing;

/// <summary>Detects a resolver that answers Discord's names with sink / private addresses (spec 7.1 "DNS problem").</summary>
public static class DnsSanity
{
    /// <summary>True if the list is empty or any address is in 0/8, 127/8, 10/8, 172.16/12, 192.168/16, :: or ::1 (IPv4-mapped IPv6 included).</summary>
    public static bool LooksPoisoned(IReadOnlyList<IPAddress> addrs)
    {
        if (addrs.Count == 0)
            return true;
        foreach (var a in addrs)
        {
            if (IsBad(a))
                return true;
        }
        return false;
    }

    private static bool IsBad(IPAddress a)
    {
        if (a.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (a.IsIPv4MappedToIPv6)
                return IsBad(a.MapToIPv4());
            return a.Equals(IPAddress.IPv6Any) || a.Equals(IPAddress.IPv6Loopback);
        }
        var b = a.GetAddressBytes();
        return b[0] == 0
            || b[0] == 127
            || b[0] == 10
            || (b[0] == 172 && (b[1] & 0xF0) == 16)
            || (b[0] == 192 && b[1] == 168);
    }
}
