using System.Net;
using Tunnel.Contracts;
using Tunnel.Core.Updates;

namespace Tunnel.Core.Tests.Updates;

public sealed class GitHubReleaseClientTests
{
    private const string Dl = "https://github.com/Flowseal/zapret-discord-youtube/releases/download/1.11.0/";

    internal static string ReleaseJson(string tag, params (string Name, string Url)[] assets)
    {
        var items = string.Join(",", assets.Select(a => $"{{\"name\":\"{a.Name}\",\"browser_download_url\":\"{a.Url}\",\"size\":1}}"));
        return $"{{\"tag_name\":\"{tag}\",\"name\":\"x\",\"assets\":[{items}]}}";
    }

    private static Task<ReleaseInfo?> Latest(FakeHttpHandler h) => new GitHubReleaseClient(h.Client()).GetLatestAsync(CancellationToken.None);

    [Fact]
    public async Task Latest_PicksZipAsset()
    {
        var h = new FakeHttpHandler().Json(TunnelConstants.FlowsealLatestReleaseApi, ReleaseJson("v1.11.0",
            ("zapret-discord-youtube-1.11.0.rar", Dl + "zapret-discord-youtube-1.11.0.rar"),
            ("zapret-discord-youtube-1.11.0.zip", Dl + "zapret-discord-youtube-1.11.0.zip"),
            ("zapret-discord-youtube-1.11.0.tar.gz", Dl + "zapret-discord-youtube-1.11.0.tar.gz")));

        var r = await Latest(h);

        Assert.NotNull(r);
        Assert.Equal("1.11.0", r.Version);
        Assert.Equal("zapret-discord-youtube-1.11.0.zip", r.AssetName);
        Assert.Equal(new Uri(Dl + "zapret-discord-youtube-1.11.0.zip"), r.AssetUrl);
    }

    [Fact]
    public async Task Latest_SendsOnlyTunnelUserAgent()
    {
        var h = new FakeHttpHandler().Json(TunnelConstants.FlowsealLatestReleaseApi, ReleaseJson("1.11.0"));
        await Latest(h);
        var ua = Assert.Single(h.Requests).Headers.UserAgent.ToString();
        Assert.StartsWith("Tunnel-Updater/", ua);
    }

    [Fact]
    public async Task Latest_ForeignDownloadHost_Null()
    {
        var h = new FakeHttpHandler().Json(TunnelConstants.FlowsealLatestReleaseApi,
            ReleaseJson("1.11.0", ("zapret-discord-youtube-1.11.0.zip", "https://evil.example/x.zip")));
        Assert.Null(await Latest(h));
    }

    [Fact]
    public async Task Latest_HttpDownloadUrl_Null()
    {
        var h = new FakeHttpHandler().Json(TunnelConstants.FlowsealLatestReleaseApi,
            ReleaseJson("1.11.0", ("zapret-discord-youtube-1.11.0.zip", "http://github.com/Flowseal/zapret-discord-youtube/releases/download/1.11.0/zapret-discord-youtube-1.11.0.zip")));
        Assert.Null(await Latest(h));
    }

    [Fact]
    public async Task Latest_Network500_NullNoThrow()
    {
        var h = new FakeHttpHandler().Status(TunnelConstants.FlowsealLatestReleaseApi, HttpStatusCode.InternalServerError);
        Assert.Null(await Latest(h));
    }

    [Fact]
    public async Task Latest_NetworkException_NullNoThrow()
    {
        var h = new FakeHttpHandler().Throw(TunnelConstants.FlowsealLatestReleaseApi);
        Assert.Null(await Latest(h));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"tag_name\":5,\"assets\":[]}")]
    [InlineData("{\"tag_name\":\"1.11.0\"}")]
    public async Task Latest_BadJson_Null(string json)
    {
        var h = new FakeHttpHandler().Json(TunnelConstants.FlowsealLatestReleaseApi, json);
        Assert.Null(await Latest(h));
    }

    [Fact]
    public async Task Latest_NoZipAsset_Null()
    {
        var h = new FakeHttpHandler().Json(TunnelConstants.FlowsealLatestReleaseApi,
            ReleaseJson("1.11.0", ("zapret-discord-youtube-1.11.0.rar", Dl + "zapret-discord-youtube-1.11.0.rar")));
        Assert.Null(await Latest(h));
    }

    [Fact]
    public async Task Latest_UnsafeTag_Null()
    {
        var h = new FakeHttpHandler().Json(TunnelConstants.FlowsealLatestReleaseApi,
            ReleaseJson("v..", ("zapret-discord-youtube-1.11.0.zip", Dl + "zapret-discord-youtube-1.11.0.zip")));
        Assert.Null(await Latest(h));
    }

    [Theory]
    [InlineData("v1.10.4", "1.10.4")]
    [InlineData(" V1.10.4 ", "1.10.4")]
    [InlineData("1.10.4", "1.10.4")]
    [InlineData("vv1", "v1")]
    public void Normalize_StripsV(string tag, string expected) => Assert.Equal(expected, VersionText.Normalize(tag));
}
