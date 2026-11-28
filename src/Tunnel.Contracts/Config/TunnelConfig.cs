using Tunnel.Contracts.Protocol;

namespace Tunnel.Contracts.Config;

/// <summary>A Windows user Tunnel was installed for (pipe ACL, Discord roots, mod folder, watchdog).</summary>
public sealed record UserRegistration(string Sid, string UserName, string LocalAppData, string Desktop, IReadOnlyList<DiscordVariant> Variants);

/// <summary><c>%ProgramData%\Tunnel\config.json</c>.</summary>
public sealed record TunnelConfig(int Schema, bool AutoOn, bool Failover, UpdateMode UpdateMode, string? SelectedStrategy,
    string? ActiveVersion, string? PreviousVersion, bool IncludeCloudflareEch, IReadOnlyList<UserRegistration> Users)
{
    public static TunnelConfig Default { get; } = new(1, true, true, UpdateMode.Offer, null, null, null, false, []);
}
