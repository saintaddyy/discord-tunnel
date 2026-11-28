using System.Text.Json;
using Tunnel.Contracts;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Control;
using Tunnel.Core.Diagnostics;
using Tunnel.Service.Tests.Fakes;

namespace Tunnel.Service.Tests;

public sealed class CommandHandlerTests : IAsyncLifetime
{
    private readonly Harness h = new();
    private CommandHandler handler = null!;

    private static readonly ClientInfo Discord = new("c1", 10, ClientKind.Discord, "S-1-5-21-1");
    private static readonly ClientInfo Installer = new("c2", 11, ClientKind.Installer, "S-1-5-21-1");
    private static readonly ClientInfo App = new("c3", 12, ClientKind.App, "S-1-5-21-1");

    public async Task InitializeAsync()
    {
        h.Config = h.Config with { SelectedStrategy = "s1" };
        h.State = h.State with { LastProbe = Harness.Probe("s1"), LastWorkingStrategy = "s1" };
        await h.StartAsync();
        handler = new CommandHandler(h.C, new DiagnosticsBuilder(h.Paths, new FakeDiagnosticsSource(), h.Time));
    }

    public async Task DisposeAsync() => await h.DisposeAsync();

    private Task<object?> Send(ClientInfo client, string cmd, object? args = null) =>
        handler.HandleAsync(client, new PipeRequest(1, cmd, args is null ? null : JsonSerializer.SerializeToElement(args, TunnelJson.Options)), CancellationToken.None);

    private Task<object?> SendRaw(ClientInfo client, string cmd, string json) =>
        handler.HandleAsync(client, new PipeRequest(1, cmd, JsonDocument.Parse(json).RootElement.Clone()), CancellationToken.None);

    private static async Task<string> Code(Func<Task> call) => (await Assert.ThrowsAsync<CommandException>(call)).Code;

    [Fact]
    public async Task GetStatus_ReturnsStatus()
    {
        var r = Assert.IsType<StatusDto>(await Send(Installer, Commands.GetStatus));
        Assert.Equal("zapret", r.Mode);
    }

    [Fact]
    public async Task Hello_RegistersMod_ReturnsStatus()
    {
        handler.OnConnected(Discord);
        var r = await Send(Discord, Commands.Hello, TunnelControllerLifecycleTests.Hello());
        Assert.IsType<StatusDto>(r);
    }

    [Fact]
    public async Task Hello_MissingArgs_BadRequest() =>
        Assert.Equal(ErrorCodes.BadRequest, await Code(() => Send(Discord, Commands.Hello)));

    [Fact]
    public async Task SelectUnknown_UnknownStrategy() =>
        Assert.Equal(ErrorCodes.UnknownStrategy, await Code(() => Send(Discord, Commands.SelectStrategy, new SelectStrategyArgs("nope"))));

    [Fact]
    public async Task SelectUnsupported_UnknownStrategy() =>
        Assert.Equal(ErrorCodes.UnknownStrategy, await Code(() => Send(Discord, Commands.SelectStrategy, new SelectStrategyArgs("bad"))));

    [Fact]
    public async Task SelectStrategy_MissingMember_BadRequest() =>
        Assert.Equal(ErrorCodes.BadRequest, await Code(() => SendRaw(Discord, Commands.SelectStrategy, "{}")));

    [Fact]
    public async Task SetSettingBadValue_BadRequest()
    {
        Assert.Equal(ErrorCodes.BadRequest, await Code(() => SendRaw(Discord, Commands.SetSetting, """{"key":"autoOn","value":"yes"}""")));
        Assert.Equal(ErrorCodes.BadRequest, await Code(() => SendRaw(Discord, Commands.SetSetting, """{"key":"updateMode","value":"later"}""")));
        Assert.Equal(ErrorCodes.BadRequest, await Code(() => SendRaw(Discord, Commands.SetSetting, """{"key":"path","value":true}""")));
    }

    [Fact]
    public async Task SetSetting_UpdateMode_Saved()
    {
        var s = Assert.IsType<StatusDto>(await SendRaw(Discord, Commands.SetSetting, """{"key":"updateMode","value":"auto"}"""));
        Assert.Equal(UpdateMode.Auto, s.Settings.UpdateMode);
        Assert.Equal(UpdateMode.Auto, h.SavedConfig.UpdateMode);
    }

    [Fact]
    public async Task SetEnabledNoDiscord_DiscordNotRunning() =>
        Assert.Equal(ErrorCodes.DiscordNotRunning, await Code(() => Send(Discord, Commands.SetEnabled, new SetEnabledArgs(true))));

    [Fact]
    public async Task SetEnabled_EmptyArgs_BadRequest() =>
        Assert.Equal(ErrorCodes.BadRequest, await Code(() => SendRaw(Discord, Commands.SetEnabled, "{}")));

    [Fact]
    public async Task StartProbeWithConflict_Conflict()
    {
        h.Scanner.Current.Add(new ConflictInfo("process:winws.exe:99", "process", "winws.exe"));
        Assert.Equal(ErrorCodes.Conflict, await Code(() => Send(Installer, Commands.StartProbe, new StartProbeArgs(false))));
    }

    [Fact]
    public async Task ReportVoice_ReturnsNoResult() =>
        Assert.Null(await Send(Discord, Commands.ReportVoice, new VoiceReportArgs(VoiceState.Connected, true, 40, "store")));

    [Fact]
    public async Task ReportProbeResult_NullChecksSkipped_ReturnsNoResult() =>
        Assert.Null(await SendRaw(Discord, Commands.ReportProbeResult, """{"probeId":"x","checks":[null]}"""));

    [Fact]
    public async Task ReportVoiceFromInstaller_NotAllowed() =>
        Assert.Equal(ErrorCodes.NotAllowed, await Code(() => Send(Installer, Commands.ReportVoice, new VoiceReportArgs(VoiceState.Connected, true, 40, "store"))));

    [Fact]
    public async Task InstallUpdateFromApp_NotAllowed() =>
        Assert.Equal(ErrorCodes.NotAllowed, await Code(() => Send(App, Commands.InstallUpdate)));

    [Fact]
    public async Task SetEnabledFromApp_ReturnsStatus()
    {
        await h.DiscordAsync(1);
        var s = Assert.IsType<StatusDto>(await Send(App, Commands.SetEnabled, new SetEnabledArgs(false)));
        Assert.False(s.Enabled);
        Assert.False(h.Runner.IsRunning);
    }

    [Fact]
    public async Task StartProbeDuringCall_CallActive()
    {
        await Send(Discord, Commands.ReportVoice, new VoiceReportArgs(VoiceState.Connected, true, 40, "store"));
        Assert.Equal(ErrorCodes.CallActive, await Code(() => Send(Discord, Commands.StartProbe, new StartProbeArgs(false))));
    }

    [Fact]
    public async Task StartProbeWhileProbing_Busy()
    {
        h.Mod.Silent = true;   // the mod never answers: the probe stays in progress
        handler.OnConnected(Discord);
        var first = Assert.IsType<StatusDto>(await Send(Discord, Commands.StartProbe, new StartProbeArgs(false)));
        Assert.Equal(BypassState.Probing, first.State);
        Assert.Equal(ErrorCodes.Busy, await Code(() => Send(Discord, Commands.StartProbe, new StartProbeArgs(false))));
        handler.OnDisconnected(Discord);   // fails the pending mod run; the prober falls back to the service checker
        await h.C.SettleAsync();
        Assert.NotEqual(BypassState.Probing, h.C.Status.State);
    }

    [Fact]
    public async Task BuildDiagnostics_ReturnsPathUnderProgramData()
    {
        var r = Assert.IsType<DiagnosticsResult>(await Send(App, Commands.BuildDiagnostics));
        Assert.StartsWith(h.Paths.DiagnosticsDir + Path.DirectorySeparatorChar, r.ZipPath, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(r.ZipPath));
    }

    [Fact]
    public async Task StopConflictUnknown_BadRequest() =>
        Assert.Equal(ErrorCodes.BadRequest, await Code(() => Send(Installer, Commands.StopConflict, new StopConflictArgs("service:sshd"))));

    [Fact]
    public async Task UnknownCommand_UnknownCommand() =>
        Assert.Equal(ErrorCodes.UnknownCommand, await Code(() => Send(Installer, "deleteEverything")));
}

internal sealed class FakeDiagnosticsSource : IDiagnosticsSource
{
    public string WinwsOutput() => "out";
    public string ConflictScan() => "none";
    public Task<string> DnsCheckAsync(CancellationToken ct) => Task.FromResult("ok");
    public string WinDivertState() => "stopped";
    public string DiscordInstalls() => "none";
    public string SystemInfo() => "test";
}
