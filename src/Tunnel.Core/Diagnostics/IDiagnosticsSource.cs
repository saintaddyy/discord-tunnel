namespace Tunnel.Core.Diagnostics;

/// <summary>
/// Live system facts for the diagnostics zip (implemented in the service host, M10).
/// No method may throw: on failure return <c>"error: …"</c> text instead. <see cref="DiagnosticsBuilder"/> still guards each call.
/// </summary>
public interface IDiagnosticsSource
{
    /// <summary>Last runner (winws) output lines.</summary>
    string WinwsOutput();

    /// <summary>One conflict per line, or <c>"none"</c>.</summary>
    string ConflictScan();

    /// <summary>discord.com / gateway.discord.gg addresses and the "poisoned" flag.</summary>
    Task<string> DnsCheckAsync(CancellationToken ct);

    /// <summary>State of the <c>WinDivert</c> driver service.</summary>
    string WinDivertState();

    /// <summary>Per registered user: variant, latest app version, index.js patch states, mod warnings.</summary>
    string DiscordInstalls();

    /// <summary>Windows version, Tunnel version, active/previous zapret versions, service uptime.</summary>
    string SystemInfo();
}
