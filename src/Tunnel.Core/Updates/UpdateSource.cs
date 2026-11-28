using Tunnel.Contracts;

namespace Tunnel.Core.Updates;

/// <summary>
/// The address of the owner's approved-versions list, or nothing. The list decides which zapret versions the SYSTEM service
/// installs, so only an address the owner wrote on purpose counts: an empty value, anything that is not absolute https, and
/// the placeholder spellings from the docs (<c>OWNER</c>, <c>&lt;owner&gt;</c>, <c>{account}</c>) all mean "updates are not configured".
/// </summary>
public static class UpdateSource
{
    /// <summary>The address built into this exe (<see cref="TunnelConstants.ApprovedVersionsUrl"/>); <c>null</c> = not configured.</summary>
    public static Uri? Configured { get; } = Parse(TunnelConstants.ApprovedVersionsUrl);

    public static Uri? Parse(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)
            || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || uri.Host.Length == 0
            || uri.UserInfo.Length != 0)
            return null;

        // GitHub names are case-insensitive and "owner" is a real account there: a placeholder is a live address.
        var path = Uri.UnescapeDataString(uri.AbsolutePath);
        if (path.IndexOfAny(['<', '>', '{', '}']) >= 0
            || path.Split('/', StringSplitOptions.RemoveEmptyEntries).Any(s => s.Equals("OWNER", StringComparison.OrdinalIgnoreCase)))
            return null;
        return uri;
    }
}
