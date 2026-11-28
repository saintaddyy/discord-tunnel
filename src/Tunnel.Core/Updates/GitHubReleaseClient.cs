using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Tunnel.Contracts;

namespace Tunnel.Core.Updates;

/// <summary>
/// Reads the latest flowseal release from the GitHub API. Foreign JSON is read with <see cref="JsonDocument"/>.
/// Any failure (network, non-200, bad JSON, no acceptable asset, unsafe tag) returns null and is logged at Debug only:
/// a failed check is silent (spec 7.1).
/// </summary>
public sealed partial class GitHubReleaseClient(HttpClient http, ILogger<GitHubReleaseClient>? log = null)
{
    public const string AllowedDownloadPrefix = "https://github.com/Flowseal/zapret-discord-youtube/releases/download/";

    private readonly ILogger log = (ILogger?)log ?? NullLogger.Instance;

    [GeneratedRegex(@"^zapret-discord-youtube-[0-9A-Za-z._-]+\.zip$", RegexOptions.CultureInvariant)]
    private static partial Regex AssetNameRegex();

    public async Task<ReleaseInfo?> GetLatestAsync(CancellationToken ct)
    {
        try
        {
            var json = await UpdaterHttp.GetStringAsync(http, new Uri(TunnelConstants.FlowsealLatestReleaseApi),
                "application/vnd.github+json", UpdaterHttp.MaxJsonBytes, ct).ConfigureAwait(false);
            var release = Parse(json);
            if (release is null)
                log.LogDebug("Latest flowseal release has no acceptable .zip asset or tag");
            return release;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            log.LogDebug(e, "Flowseal release check failed");
            return null;
        }
    }

    internal static ReleaseInfo? Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("tag_name", out var tag) || tag.ValueKind != JsonValueKind.String
            || !root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            return null;

        var version = VersionText.Normalize(tag.GetString()!);
        if (!TunnelPaths.IsSafeVersion(version))
            return null;

        foreach (var asset in assets.EnumerateArray())
        {
            if (asset.ValueKind != JsonValueKind.Object
                || !asset.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String
                || !AssetNameRegex().IsMatch(name.GetString()!))
                continue;

            if (!asset.TryGetProperty("browser_download_url", out var url) || url.ValueKind != JsonValueKind.String)
                return null;
            var text = url.GetString()!;
            if (!text.StartsWith(AllowedDownloadPrefix, StringComparison.Ordinal)
                || !Uri.TryCreate(text, UriKind.Absolute, out var uri)
                || !IsAllowedDownloadUrl(uri))
                return null;

            return new ReleaseInfo(version, name.GetString()!, uri);
        }
        return null;
    }

    /// <summary>The asset is a flowseal <c>.zip</c> (plain file name) served from the flowseal releases path on github.com over https.</summary>
    internal static bool IsAcceptableAsset(string assetName, Uri assetUrl) =>
        AssetNameRegex().IsMatch(assetName) && IsAllowedDownloadUrl(assetUrl);

    private static bool IsAllowedDownloadUrl(Uri uri) =>
        uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.AbsoluteUri.StartsWith(AllowedDownloadPrefix, StringComparison.Ordinal);
}
