using Tunnel.Core.Strategies;

namespace Tunnel.Core.Tests.Strategies;

public class DiscordScopeTransformTests
{
    static readonly string[] Old = ["--wf-tcp=80,443,2053,%GameFilterTCP%", "--wf-udp=443,19294-19344,%GameFilterUDP%",
      "--filter-udp=19294-19344,50000-50100", "--filter-l7=discord,stun", "--dpi-desync=fake", "--new",
      "--filter-tcp=2053,2083", "--hostlist-domains=discord.media", "--dpi-desync=multisplit", "--new",
      "--filter-tcp=443", "--hostlist=%LISTS%list-general.txt", "--hostlist=%LISTS%list-general-user.txt", "--hostlist-exclude=%LISTS%list-exclude.txt", "--dpi-desync=fake", "--new",
      "--filter-tcp=443", "--hostlist=%LISTS%list-google.txt", "--dpi-desync=fake", "--new",
      "--filter-udp=443", "--ipset=%LISTS%ipset-all.txt", "--dpi-desync=fake", "--new",
      "--filter-tcp=%GameFilterTCP%", "--dpi-desync=fake"];

    [Fact] public void Old_KeepsDiscordAndGeneral_DropsRest()
    {
        var r = DiscordScopeTransform.Apply(Old);
        Assert.Equal("--wf-tcp=80,443,2053", r[0]);
        Assert.Equal("--wf-udp=443,19294-19344", r[1]);
        Assert.Equal(2, r.Count(a => a == "--new"));
        Assert.Contains("--hostlist=%LISTS%tunnel-discord.txt", r);
        Assert.Contains("--hostlist-exclude=%LISTS%list-exclude.txt", r);
        Assert.DoesNotContain(r, a => a.Contains("list-google") || a.Contains("ipset-all") || a.Contains("GameFilter") || a.Contains("list-general"));
    }

    [Fact] public void General_HostlistReplacedAtFirstPosition()
    {
        var r = DiscordScopeTransform.Apply(Old);
        var i = r.ToList().IndexOf("--hostlist=%LISTS%tunnel-discord.txt");
        Assert.Equal("--filter-tcp=443", r[i - 1]);
        Assert.Equal("--hostlist-exclude=%LISTS%list-exclude.txt", r[i + 1]);
        Assert.Single(r, a => a.StartsWith("--hostlist=") );
    }

    [Fact] public void UnknownProfile_Throws() =>
        Assert.Contains("unknown profile", Assert.Throws<StrategyParseException>(() => DiscordScopeTransform.Apply([.. Old, "--new", "--filter-tcp=9999", "--dpi-desync=fake"])).Message);

    [Fact] public void NoDiscordProfile_Throws() =>
        Assert.Contains("no Discord profile", Assert.Throws<StrategyParseException>(() => DiscordScopeTransform.Apply(["--wf-tcp=443", "--filter-tcp=443", "--hostlist=%LISTS%list-google.txt"])).Message);

    [Fact] public void Zapret2_KeepsLuaInitAndTemplates()
    {
        string[] z2 = ["--wf-tcp-out=80,443,%GameFilterTCP%", "--lua-init=@%LUA%zapret-lib.lua", "--template=h", "--lua-desync=x", "--new",
                       "--name=Discord Voice", "--filter-udp=19294-19344", "--filter-l7=discord,stun", "--lua-desync=fake"];
        var r = DiscordScopeTransform.Apply(z2);
        Assert.Equal("--wf-tcp-out=80,443", r[0]);
        Assert.Contains("--lua-init=@%LUA%zapret-lib.lua", r);
        Assert.Contains("--template=h", r);
        Assert.Equal(z2.Length, r.Count);
    }

    [Fact] public void WfEntry_OnlyGameFilter_DroppedEntirely() =>
        Assert.Equal(["--wf-tcp=443", "--filter-l7=discord"], DiscordScopeTransform.Apply(["--wf-tcp=443", "--wf-udp=%GameFilterUDP%", "--filter-l7=discord"]));

    [Fact] public void FilterL7_StunOnly_IsNotDiscord() =>
        Assert.Throws<StrategyParseException>(() => DiscordScopeTransform.Apply(["--filter-l7=stun", "--dpi-desync=fake"]));
}
