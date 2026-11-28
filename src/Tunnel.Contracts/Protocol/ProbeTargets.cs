using System.Text.Json;

namespace Tunnel.Contracts.Protocol;

/// <summary>
/// One reachability check (contracts/probe-targets.json, shared with the mod). Success rule: new connection, redirects followed;
/// HTTP final status below 500 and body bytes at least MinBytes within the timeout (MinBytes 0: read to the end; above 0: abort
/// as soon as MinBytes arrived). WebSocketHello (service): first frame is JSON with "op":10; the mod GETs <see cref="ModUrl"/>
/// instead (any HTTP response = success).
/// </summary>
public sealed record ProbeTarget(string Id, string Url, ProbeKind Kind, long MinBytes, bool IsControl, string? ModUrl);

public static class ProbeTargets
{
    /// <summary>All targets in file order, loaded from the embedded probe-targets.json.</summary>
    public static IReadOnlyList<ProbeTarget> All { get; } = Load();

    public static IReadOnlyList<ProbeTarget> Discord { get; } = [.. All.Where(t => !t.IsControl)];

    public static IReadOnlyList<ProbeTarget> Control { get; } = [.. All.Where(t => t.IsControl)];

    private static List<ProbeTarget> Load()
    {
        using var s = typeof(ProbeTargets).Assembly.GetManifestResourceStream("probe-targets.json")
            ?? throw new InvalidOperationException("Embedded resource probe-targets.json is missing");
        return JsonSerializer.Deserialize<List<ProbeTarget>>(s, TunnelJson.Options)
            ?? throw new InvalidOperationException("probe-targets.json is empty");
    }
}
