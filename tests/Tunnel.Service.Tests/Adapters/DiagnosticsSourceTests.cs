using Microsoft.Extensions.Time.Testing;
using Tunnel.Contracts.Config;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Abstractions;
using Tunnel.Platform.Services;
using Tunnel.Service.Adapters;
using Tunnel.Service.Tests.Fakes;

namespace Tunnel.Service.Tests.Adapters;

public sealed class DiagnosticsSourceTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "tunnel-diag-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(root, true);
        }
        catch (IOException)
        {
        }
    }

    private DiagnosticsSource Create(TunnelConfig cfg, IUserContext users, FakeScanner? scanner = null, FakeServices? services = null) =>
        new(() => ["line 1", "line 2"], scanner ?? new FakeScanner(), new FakeDns(), services ?? new FakeServices(), users, () => cfg,
            new FakeTimeProvider(), DateTimeOffset.UnixEpoch);

    [Fact]
    public void DiscordInstalls_ReadsAsTheUser_ShowsPatchState_NoPaths()
    {
        var core = Path.Combine(root, "Discord", "app-1.0.9270", "modules", "discord_desktop_core-1", "discord_desktop_core");
        Directory.CreateDirectory(core);
        File.WriteAllText(Path.Combine(core, "index.js"), "module.exports = require('./core.asar');\n");
        var user = new UserRegistration("S-1-5-21-9", "someone", root, @"C:\Users\someone\Desktop", [DiscordVariant.Stable]);
        var users = new RecordingUserContext();

        var text = Create(TunnelConfig.Default with { Users = [user] }, users).DiscordInstalls();

        Assert.Equal(["S-1-5-21-9"], users.Sids);
        Assert.Contains("Stable app-1.0.9270", text);
        Assert.Contains("app-1.0.9270/discord_desktop_core-1: Stock", text);
        Assert.DoesNotContain(root, text);
        Assert.DoesNotContain("someone", text);
    }

    [Fact]
    public void DiscordInstalls_UserNotLoggedOn_SaysSo()
    {
        var user = new UserRegistration("S-1-5-21-9", "x", root, root, [DiscordVariant.Stable]);
        var text = Create(TunnelConfig.Default with { Users = [user] }, new RecordingUserContext { NotLoggedOn = true }).DiscordInstalls();
        Assert.Contains("not logged on", text);
    }

    [Fact]
    public async Task Parts_DoNotThrow()
    {
        var scanner = new FakeScanner();
        scanner.Current.Add(new ConflictInfo("service:zapret", "service", "zapret"));
        var services = new FakeServices();
        services.Status["WinDivert"] = SvcStatus.Running;
        var s = Create(TunnelConfig.Default, new RecordingUserContext(), scanner, services);

        Assert.Contains("line 2", s.WinwsOutput());
        Assert.Contains("service zapret", s.ConflictScan());
        Assert.StartsWith("Running", s.WinDivertState());
        Assert.Contains("discord.com", await s.DnsCheckAsync(CancellationToken.None));
        Assert.Contains("zapret active", s.SystemInfo());
        Assert.Equal("no registered users", s.DiscordInstalls());
    }
}

internal sealed class RecordingUserContext : IUserContext
{
    public List<string> Sids { get; } = [];

    public bool NotLoggedOn { get; set; }

    public T RunAs<T>(string sid, Func<T> action)
    {
        Sids.Add(sid);
        if (NotLoggedOn)
            throw new UserNotLoggedOnException(sid);
        return action();
    }
}
