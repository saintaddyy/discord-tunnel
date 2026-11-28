using System.Text.Json;
using Microsoft.Extensions.Logging;
using Tunnel.Contracts;

namespace Tunnel.Core.Updates;

/// <summary>
/// Tunnel's owner-approved list <c>{ "schema": 1, "versions": [ { "version", "sha256" } ] }</c> (spec 11.1 Q3).
/// Fail-closed: anything unreadable is an empty list, so nothing gets installed.
/// </summary>
public sealed class ApprovedVersions
{
    public static ApprovedVersions Empty { get; } = new(new Dictionary<string, string>(StringComparer.Ordinal));

    private readonly IReadOnlyDictionary<string, string> hashes;   // version -> lowercase hex

    private ApprovedVersions(IReadOnlyDictionary<string, string> hashes) => this.hashes = hashes;

    public static ApprovedVersions Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("schema", out var schema) || schema.ValueKind != JsonValueKind.Number
                || !schema.TryGetInt32(out var s) || s != 1
                || !root.TryGetProperty("versions", out var versions) || versions.ValueKind != JsonValueKind.Array)
                return Empty;

            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var entry in versions.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object
                    || !entry.TryGetProperty("version", out var v) || v.ValueKind != JsonValueKind.String
                    || !entry.TryGetProperty("sha256", out var h) || h.ValueKind != JsonValueKind.String)
                    continue;
                var version = v.GetString()!;
                var hash = h.GetString()!;
                if (!TunnelPaths.IsSafeVersion(version) || !IsSha256Hex(hash))
                    continue;
                map[version] = hash.ToLowerInvariant();
            }
            return new ApprovedVersions(map);
        }
        catch (JsonException)
        {
            return Empty;
        }
    }

    public bool Lists(string version) => hashes.ContainsKey(version);

    public bool Matches(string version, string sha256Hex) =>
        IsSha256Hex(sha256Hex) && hashes.TryGetValue(version, out var h) && string.Equals(h, sha256Hex, StringComparison.OrdinalIgnoreCase);

    /// <summary>GET the list from <paramref name="url"/>; any failure → empty. There is no default address: the service passes
    /// <see cref="UpdateSource.Configured"/> and never calls this when that is <c>null</c>.</summary>
    public static async Task<ApprovedVersions> FetchAsync(HttpClient http, Uri url, CancellationToken ct, ILogger? log = null)
    {
        try
        {
            var json = await UpdaterHttp.GetStringAsync(http, url, null, UpdaterHttp.MaxJsonBytes, ct).ConfigureAwait(false);
            return Parse(json);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            log?.LogDebug(e, "Approved versions fetch failed");
            return Empty;
        }
    }

    private static bool IsSha256Hex(string s) => s.Length == 64 && s.All(char.IsAsciiHexDigit);
}
