using System.Net;

namespace Tunnel.Core.Probing;

/// <summary>Resolves a host name with the system resolver (the one Discord uses).</summary>
public interface IDnsCheck
{
    /// <summary>Empty list when the name does not resolve; never throws for resolver errors.</summary>
    Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken ct);
}

/// <summary>Real <see cref="IDnsCheck"/> over <see cref="Dns.GetHostAddressesAsync(string, CancellationToken)"/>.</summary>
public sealed class SystemDnsCheck : IDnsCheck
{
    public async Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken ct)
    {
        try
        {
            return await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is System.Net.Sockets.SocketException or ArgumentException)
        {
            return [];
        }
    }
}
