using Tunnel.Contracts.Config;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Abstractions;
using Tunnel.Service;

namespace Tunnel.Service.Tests;

public sealed class StatusBuilderTests
{
    private static readonly IReadOnlyList<StrategyInfo> Catalog =
    [
        new("general", "general.bat", true, null, new WinwsLaunch("w.exe", [], ".")),
        new("general (ALT5)", "general (ALT5).bat", false, "no hostlist", null),
    ];

    private static ControllerSnapshot Base() => new(
        Probing: false, Probe: null, Conflicts: [], Wanted: false, ManualOverride: null, DiscordRunning: false, AutoOn: true,
        Running: false, FilesMissing: false, ProbeAbort: null, NoWorkingStrategy: false, WinwsExited: false,
        Strategy: "general", Catalog: Catalog, LastProbe: null, ActiveVersion: "1.10.4", PingMs: null, Voice: VoiceState.Unknown,
        Update: new UpdateInfo(UpdateState.Idle, null), Settings: new SettingsDto(true, true, UpdateMode.Offer), ServiceVersion: "1.0.0");

    private static readonly ConflictInfo Gdpi = new("service:GoodbyeDPI", "service", "GoodbyeDPI");

    public static TheoryData<string, BypassState, Health, StatusReason> Rows() => new()
    {
        { "probing", BypassState.Probing, Health.Yellow, StatusReason.Ok },
        { "conflict", BypassState.Error, Health.Red, StatusReason.Conflict },
        { "filesMissing", BypassState.Error, Health.Red, StatusReason.FilesMissing },
        { "noInternet", BypassState.Error, Health.Yellow, StatusReason.NoInternet },
        { "dnsProblem", BypassState.Error, Health.Red, StatusReason.DnsProblem },
        { "gaveUp", BypassState.On, Health.Red, StatusReason.NoWorkingStrategy },
        { "winwsExited", BypassState.Error, Health.Red, StatusReason.WinwsExited },
        { "noStrategy", BypassState.Error, Health.Red, StatusReason.NoStrategySelected },
        { "needsNewer", BypassState.On, Health.Yellow, StatusReason.UpdateNeedsNewerTunnel },
        { "running", BypassState.On, Health.Green, StatusReason.Ok },
        { "offNoDiscord", BypassState.Off, Health.Green, StatusReason.DiscordNotRunning },
        { "manualOff", BypassState.Off, Health.Yellow, StatusReason.ManualOff },
        { "autoOnOff", BypassState.Off, Health.Yellow, StatusReason.ManualOff },
        { "starting", BypassState.Starting, Health.Yellow, StatusReason.Ok },
    };

    [Theory]
    [MemberData(nameof(Rows))]
    public void Table(string row, BypassState state, Health health, StatusReason reason)
    {
        var wanted = Base() with { Wanted = true, DiscordRunning = true };
        var s = row switch
        {
            "probing" => Base() with { Probing = true, Conflicts = [Gdpi], FilesMissing = true },
            "conflict" => wanted with { Conflicts = [Gdpi], FilesMissing = true },
            "filesMissing" => wanted with { FilesMissing = true, ProbeAbort = StatusReason.NoInternet },
            "noInternet" => wanted with { ProbeAbort = StatusReason.NoInternet, NoWorkingStrategy = true },
            "dnsProblem" => wanted with { ProbeAbort = StatusReason.DnsProblem },
            "gaveUp" => wanted with { Running = true, NoWorkingStrategy = true, WinwsExited = true },
            "winwsExited" => wanted with { WinwsExited = true, Strategy = null },
            "noStrategy" => wanted with { Strategy = null },
            "needsNewer" => wanted with { Running = true, Update = new UpdateInfo(UpdateState.NeedsNewerTunnel, "1.11.0") },
            "running" => wanted with { Running = true },
            "offNoDiscord" => Base(),
            "manualOff" => Base() with { DiscordRunning = true, ManualOverride = false },
            "autoOnOff" => Base() with { DiscordRunning = true, AutoOn = false },
            "starting" => wanted,
            _ => throw new ArgumentException(row),
        };

        var dto = StatusBuilder.Build(s);

        Assert.Equal((state, health, reason), (dto.State, dto.Health, dto.Reason));
    }

    [Fact]
    public void Mode_IsZapret() => Assert.Equal("zapret", StatusBuilder.Build(Base()).Mode);

    [Fact]
    public void ConflictsAlwaysShown_EnabledFollowsWanted()
    {
        var dto = StatusBuilder.Build(Base() with { Conflicts = [Gdpi] });
        Assert.Equal([Gdpi], dto.Conflicts);
        Assert.False(dto.Enabled);
        Assert.Equal(StatusReason.DiscordNotRunning, dto.Reason);
    }

    [Fact]
    public void Strategies_CarryLastResultOfActiveVersionOnly()
    {
        var result = new StrategyProbeResult("general", ProbeOutcome.Ok, 4, 4, 120);
        var probe = new ProbeReport(DateTimeOffset.UnixEpoch, "1.10.4", "mod", new BaselineResult(true, true, false), [result]);

        var dto = StatusBuilder.Build(Base() with { LastProbe = probe });
        Assert.Equal(["general", "general (ALT5)"], dto.Strategies.Select(s => s.Id));
        Assert.Equal(result, dto.Strategies[0].LastResult);
        Assert.False(dto.Strategies[1].Supported);

        var old = StatusBuilder.Build(Base() with { LastProbe = probe with { Version = "1.9.0" } });
        Assert.Null(old.Strategies[0].LastResult);
    }
}
