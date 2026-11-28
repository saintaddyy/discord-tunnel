using System.Net;
using System.Security.Cryptography;
using Tunnel.Core.Updates;

namespace Tunnel.Core.Tests.Updates;

public sealed class ReleaseDownloadTests : IDisposable
{
    private const string Url = "https://github.com/Flowseal/zapret-discord-youtube/releases/download/1.10.4/zapret-discord-youtube-1.10.4.zip";

    private readonly string dir = Directory.CreateTempSubdirectory("tunnel-dl-").FullName;

    private string Target => Path.Combine(dir, "z.zip");

    [Fact]
    public void PinnedAssetUrl_IsTheFlowsealReleaseAsset()
    {
        Assert.Equal(Url, ReleaseDownload.PinnedAssetUrl("1.10.4").AbsoluteUri);
        Assert.Equal("zapret-discord-youtube-1.10.4.zip", ReleaseDownload.AssetName("1.10.4"));
    }

    [Theory, InlineData("../1.10.4"), InlineData(""), InlineData("1.10.4/x"), InlineData("a b")]
    public void PinnedAssetUrl_RefusesUnsafeVersions(string version) =>
        Assert.Throws<ArgumentException>(() => ReleaseDownload.PinnedAssetUrl(version));

    [Fact]
    public async Task Download_WritesTheFile_ReturnsItsHash_AndReportsProgress()
    {
        var bytes = RandomNumberGenerator.GetBytes(200_000);
        var handler = new FakeHttpHandler().Bytes(Url, bytes);
        using var http = handler.Client();
        var reports = new List<DownloadProgress>();

        var sha = await ReleaseDownload.DownloadAsync(http, new Uri(Url), Target, 1_000_000, CancellationToken.None, new SyncProgress(reports));

        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), sha);
        Assert.Equal(bytes, File.ReadAllBytes(Target));
        Assert.Equal(sha, ReleaseDownload.HashFile(Target));
        Assert.Equal(new DownloadProgress(bytes.Length, bytes.Length), reports[^1]);
        Assert.StartsWith("Tunnel-Updater/", Assert.Single(handler.Requests).Headers.UserAgent.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Download_NotFound_Throws()
    {
        using var http = new FakeHttpHandler().Client();
        var e = await Assert.ThrowsAsync<HttpRequestException>(() =>
            ReleaseDownload.DownloadAsync(http, new Uri(Url), Target, 1_000_000, CancellationToken.None));
        Assert.Equal(HttpStatusCode.NotFound, e.StatusCode);
    }

    [Fact]
    public async Task Download_OverTheLimit_Throws()
    {
        using var http = new FakeHttpHandler().Bytes(Url, new byte[1000]).Client();
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            ReleaseDownload.DownloadAsync(http, new Uri(Url), Target, 999, CancellationToken.None));
    }

    [Fact]
    public async Task Download_StalledBody_TimesOut()
    {
        using var http = new HttpClient(new StallingHandler());
        await Assert.ThrowsAsync<TimeoutException>(() =>
            ReleaseDownload.DownloadAsync(http, new Uri(Url), Target, 1_000_000, CancellationToken.None, readTimeout: TimeSpan.FromMilliseconds(200)));
    }

    [Fact]
    public async Task Download_Cancelled_ThrowsCancellation_NotTimeout()
    {
        using var http = new HttpClient(new StallingHandler());
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ReleaseDownload.DownloadAsync(http, new Uri(Url), Target, 1_000_000, cts.Token, readTimeout: TimeSpan.FromMinutes(5)));
    }

    [Theory]
    [InlineData("ab", "ab", false)]
    [InlineData("291af673bd0238506f9548e0e94ca0abf244000f4c9a06960544fb01c5f97b34", "291AF673BD0238506F9548E0E94CA0ABF244000F4C9A06960544FB01C5F97B34", true)]
    [InlineData("291af673bd0238506f9548e0e94ca0abf244000f4c9a06960544fb01c5f97b34", "391af673bd0238506f9548e0e94ca0abf244000f4c9a06960544fb01c5f97b34", false)]
    [InlineData(null, null, false)]
    public void HashMatches(string? expected, string? actual, bool match) => Assert.Equal(match, ReleaseDownload.HashMatches(expected, actual));

    public void Dispose()
    {
        try
        {
            Directory.Delete(dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private sealed class SyncProgress(List<DownloadProgress> into) : IProgress<DownloadProgress>
    {
        public void Report(DownloadProgress value) => into.Add(value);
    }

    /// <summary>Answers 200 with a body that never sends a byte until cancelled.</summary>
    private sealed class StallingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new StallingStream()) });
    }

    private sealed class StallingStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            return 0;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }
}
