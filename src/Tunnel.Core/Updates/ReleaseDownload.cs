using System.Security.Cryptography;
using Tunnel.Contracts;

namespace Tunnel.Core.Updates;

/// <summary>Bytes of a download so far; <see cref="Total"/> is the Content-Length when the server sent one.</summary>
public readonly record struct DownloadProgress(long Received, long? Total);

/// <summary>
/// Streams a flowseal release zip to disk and hashes it on the way (SHA-256, lowercase hex). Used by the updater
/// (<see cref="UpdateManager"/>) and by the installer for the pinned version (<see cref="PinnedAssetUrl"/>). The caller compares the
/// hash with the approved one before anything is unpacked.
/// </summary>
public static class ReleaseDownload
{
    /// <summary>Upper bound for a release zip (100 MB; 1.10.4 is about 1.5 MB).</summary>
    public const long DefaultMaxBytes = 100_000_000;

    /// <summary>The asset file name flowseal publishes for <paramref name="version"/>.</summary>
    public static string AssetName(string version) => $"zapret-discord-youtube-{version}.zip";

    /// <summary>
    /// <c>https://github.com/Flowseal/zapret-discord-youtube/releases/download/&lt;version&gt;/zapret-discord-youtube-&lt;version&gt;.zip</c>:
    /// flowseal tags its releases with the bare version (the same tag <c>build/fetch-zapret.ps1</c> looks up). Built directly,
    /// so the install needs no api.github.com request (unauthenticated API calls are rate-limited per IP).
    /// </summary>
    public static Uri PinnedAssetUrl(string version)
    {
        if (!TunnelPaths.IsSafeVersion(version))
            throw new ArgumentException($"Unsafe zapret version '{version}'", nameof(version));
        var name = AssetName(version);
        var url = new Uri(GitHubReleaseClient.AllowedDownloadPrefix + version + "/" + name);
        if (!GitHubReleaseClient.IsAcceptableAsset(name, url))
            throw new ArgumentException($"zapret version '{version}' does not give an acceptable asset URL", nameof(version));
        return url;
    }

    /// <summary>
    /// GET <paramref name="url"/> into <paramref name="path"/> (created or overwritten) and return its SHA-256. Throws
    /// <see cref="HttpRequestException"/> on a non-success status, <see cref="InvalidDataException"/> above
    /// <paramref name="maxBytes"/>, and <see cref="TimeoutException"/> when <paramref name="readTimeout"/> passes without a single
    /// byte arriving (a connection that freezes in the middle of the body; HttpClient's own timeout ends at the headers).
    /// </summary>
    public static async Task<string> DownloadAsync(HttpClient http, Uri url, string path, long maxBytes, CancellationToken ct,
        IProgress<DownloadProgress>? progress = null, TimeSpan? readTimeout = null)
    {
        using var req = UpdaterHttp.Get(url);
        using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)resp.StatusCode}", null, resp.StatusCode);
        var length = resp.Content.Headers.ContentLength;
        if (length > maxBytes)
            throw new InvalidDataException("Download exceeds the size limit");

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        await using (var input = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
        await using (var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            var buffer = new byte[81920];
            long total = 0;
            progress?.Report(new DownloadProgress(0, length));
            while (true)
            {
                if (readTimeout is { } t)
                    readCts.CancelAfter(t);
                int read;
                try
                {
                    read = await input.ReadAsync(buffer, readCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested && readTimeout is not null)
                {
                    throw new TimeoutException($"No data for {readTimeout.Value.TotalSeconds:0} s");
                }
                if (read == 0)
                    break;
                total += read;
                if (total > maxBytes)
                    throw new InvalidDataException("Download exceeds the size limit");
                hash.AppendData(buffer, 0, read);
                await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                progress?.Report(new DownloadProgress(total, length));
            }
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    /// <summary>SHA-256 of a file on disk, lowercase hex (for a zip the user picked by hand).</summary>
    public static string HashFile(string path)
    {
        using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexStringLower(SHA256.HashData(s));
    }

    /// <summary>True when <paramref name="actual"/> is a SHA-256 hex string equal to <paramref name="expected"/> (case-insensitive).</summary>
    public static bool HashMatches(string? expected, string? actual) =>
        IsSha256Hex(expected) && IsSha256Hex(actual) && string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase);

    public static bool IsSha256Hex(string? s) => s is { Length: 64 } && s.All(char.IsAsciiHexDigit);
}
