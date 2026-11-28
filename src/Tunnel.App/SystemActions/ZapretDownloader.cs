using System.Net.Http;
using Tunnel.Core.Updates;

namespace Tunnel.App.SystemActions;

/// <summary>Downloads the pinned zapret release zip (a fake in the installer tests: no network there).</summary>
public interface IZapretDownloader
{
    /// <summary>
    /// GET <paramref name="url"/> into <paramref name="path"/> and return its SHA-256 (lowercase hex). Throws
    /// <see cref="HttpRequestException"/>, <see cref="System.IO.IOException"/>, <see cref="System.IO.InvalidDataException"/> or
    /// <see cref="TimeoutException"/> on failure; <see cref="OperationCanceledException"/> only when <paramref name="ct"/> is cancelled.
    /// </summary>
    Task<string> DownloadAsync(Uri url, string path, IProgress<DownloadProgress>? progress, CancellationToken ct);
}

/// <summary>
/// <see cref="ReleaseDownload"/> over a dedicated HttpClient (system proxy, redirects to GitHub's asset host allowed):
/// connect within 15 s, headers within 30 s, never 30 s without a byte, the whole zip within 10 minutes.
/// </summary>
public sealed class ZapretDownloader : IZapretDownloader
{
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan HeadersTimeout = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan TotalLimit = TimeSpan.FromMinutes(10);

    private static readonly HttpClient Http = new(new SocketsHttpHandler { ConnectTimeout = ConnectTimeout }) { Timeout = HeadersTimeout };

    public async Task<string> DownloadAsync(Uri url, string path, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TotalLimit);
        try
        {
            return await ReleaseDownload.DownloadAsync(Http, url, path, ReleaseDownload.DefaultMaxBytes, limit.Token, progress, ReadTimeout)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException e) when (!ct.IsCancellationRequested)
        {
            // HttpClient.Timeout and the overall limit both surface as a cancellation the caller did not ask for.
            throw new TimeoutException(limit.IsCancellationRequested
                ? $"The download took longer than {TotalLimit.TotalMinutes:0} minutes"
                : $"No answer within {HeadersTimeout.TotalSeconds:0} s", e);
        }
    }
}
