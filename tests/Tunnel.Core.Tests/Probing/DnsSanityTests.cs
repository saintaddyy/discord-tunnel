using System.Net;
using Tunnel.Core.Probing;

namespace Tunnel.Core.Tests.Probing;

public class DnsSanityTests
{
    [Theory, InlineData("0.0.0.0"), InlineData("127.0.0.1"), InlineData("10.1.2.3"), InlineData("192.168.0.1"), InlineData("::1"),
     InlineData("::"), InlineData("172.16.0.1"), InlineData("172.31.255.255"), InlineData("0.1.2.3"), InlineData("::ffff:127.0.0.1")]
    public void Dns_Poisoned(string ip) => Assert.True(DnsSanity.LooksPoisoned([IPAddress.Parse(ip)]));

    [Fact] public void Dns_Public_Ok() => Assert.False(DnsSanity.LooksPoisoned([IPAddress.Parse("162.159.135.232")]));

    [Theory, InlineData("172.32.0.1"), InlineData("172.15.255.255"), InlineData("2606:4700::6810:1"), InlineData("11.0.0.1")]
    public void Dns_NearMiss_NotPoisoned(string ip) => Assert.False(DnsSanity.LooksPoisoned([IPAddress.Parse(ip)]));

    [Fact] public void Dns_Empty_Poisoned() => Assert.True(DnsSanity.LooksPoisoned([]));

    [Fact]
    public void Dns_AnyBad_Poisoned() =>
        Assert.True(DnsSanity.LooksPoisoned([IPAddress.Parse("162.159.135.232"), IPAddress.Parse("127.0.0.1")]));
}
