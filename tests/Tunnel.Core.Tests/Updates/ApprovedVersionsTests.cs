using System.Net;
using Tunnel.Core.Updates;

namespace Tunnel.Core.Tests.Updates;

public sealed class ApprovedVersionsTests
{
    private const string Url = "https://raw.githubusercontent.com/someone/discord-tunnel/main/approved-versions.json";

    private static readonly string Hash = "ab" + new string('0', 62);

    [Fact]
    public void Approved_MatchesHashCaseInsensitive()
    {
        var a = ApprovedVersions.Parse("{\"schema\":1,\"versions\":[{\"version\":\"1.10.4\",\"sha256\":\"AB" + new string('0', 62) + "\"}]}");
        Assert.True(a.Lists("1.10.4"));
        Assert.True(a.Matches("1.10.4", Hash));
        Assert.False(a.Matches("1.10.5", Hash));
        Assert.False(a.Matches("1.10.4", "cd" + new string('0', 62)));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"schema\":2,\"versions\":[{\"version\":\"1.10.4\",\"sha256\":\"ab00000000000000000000000000000000000000000000000000000000000000\"}]}")]
    [InlineData("{\"versions\":[{\"version\":\"1.10.4\",\"sha256\":\"ab00000000000000000000000000000000000000000000000000000000000000\"}]}")]
    [InlineData("{\"schema\":1}")]
    [InlineData("null")]
    public void Parse_Bad_Empty(string json) => Assert.False(ApprovedVersions.Parse(json).Lists("1.10.4"));

    [Fact]
    public void Parse_SkipsBadEntries()
    {
        var a = ApprovedVersions.Parse("{\"schema\":1,\"versions\":[{\"version\":\"1.0\",\"sha256\":\"short\"},{\"version\":\"..\",\"sha256\":\"" + Hash +
            "\"},null,{\"version\":\"1.2\"},{\"version\":\"1.3\",\"sha256\":\"" + Hash + "\"}]}");
        Assert.False(a.Lists("1.0"));
        Assert.False(a.Lists(".."));
        Assert.False(a.Lists("1.2"));
        Assert.True(a.Matches("1.3", Hash));
    }

    [Fact]
    public void Matches_NonHexOrWrongLength_False()
    {
        var a = ApprovedVersions.Parse("{\"schema\":1,\"versions\":[{\"version\":\"1.0\",\"sha256\":\"" + Hash + "\"}]}");
        Assert.False(a.Matches("1.0", ""));
        Assert.False(a.Matches("1.0", Hash + "00"));
    }

    [Fact]
    public async Task Approved_FetchFails_Empty()
    {
        var h = new FakeHttpHandler().Status(Url, HttpStatusCode.NotFound);
        var a = await ApprovedVersions.FetchAsync(new HttpClient(h), new Uri(Url), CancellationToken.None);
        Assert.False(a.Lists("1.10.4"));

        var h2 = new FakeHttpHandler().Throw(Url);
        Assert.False((await ApprovedVersions.FetchAsync(new HttpClient(h2), new Uri(Url), CancellationToken.None)).Lists("1.10.4"));
    }

    [Fact]
    public async Task Fetch_GivenUrl_ParsesAndSendsOnlyTunnelsUserAgent()
    {
        var h = new FakeHttpHandler().Json(Url, "{\"schema\":1,\"versions\":[{\"version\":\"1.10.4\",\"sha256\":\"" + Hash + "\"}]}");
        var a = await ApprovedVersions.FetchAsync(new HttpClient(h), new Uri(Url), CancellationToken.None);
        Assert.True(a.Matches("1.10.4", Hash));
        var request = Assert.Single(h.Requests);
        Assert.Equal(Url, request.RequestUri!.AbsoluteUri);
        Assert.StartsWith("Tunnel-Updater/", request.Headers.UserAgent.ToString());
    }
}
