using Tunnel.Contracts;
using Tunnel.Core.Updates;

namespace Tunnel.Core.Tests.Updates;

public sealed class UpdateSourceTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("approved-versions.json")]
    [InlineData("http://raw.githubusercontent.com/someone/tunnel/main/approved-versions.json")]
    [InlineData("file:///C:/approved-versions.json")]
    [InlineData("https://user:pw@example.test/approved-versions.json")]
    [InlineData("https://raw.githubusercontent.com/OWNER/discord-tunnel/main/approved-versions.json")]
    [InlineData("https://raw.githubusercontent.com/owner/discord-tunnel/main/approved-versions.json")]
    [InlineData("https://raw.githubusercontent.com/<owner>/<repo>/main/approved-versions.json")]
    [InlineData("https://raw.githubusercontent.com/%3Cowner%3E/repo/main/approved-versions.json")]
    [InlineData("https://raw.githubusercontent.com/{account}/{repo}/main/approved-versions.json")]
    public void Parse_NotAnOwnerWrittenHttpsAddress_Null(string? url) => Assert.Null(UpdateSource.Parse(url));

    [Theory]
    [InlineData("https://raw.githubusercontent.com/someone/discord-tunnel/main/approved-versions.json")]
    [InlineData("https://raw.githubusercontent.com/saintaddyy/discord-tunnel/main/approved-versions.json")]
    public void Parse_RealAddress_Kept(string url) => Assert.Equal(url, UpdateSource.Parse(" " + url + " ")!.AbsoluteUri);

    /// <summary>The address compiled into the exe is a real https address that <see cref="UpdateSource"/> accepts, never a placeholder.</summary>
    [Fact]
    public void BuiltInAddress_IsValid_AndIsWhatTheServiceUses()
    {
        var url = TunnelConstants.ApprovedVersionsUrl;
        var parsed = UpdateSource.Parse(url);
        Assert.NotNull(parsed);
        Assert.Equal(parsed, UpdateSource.Configured);
    }
}
