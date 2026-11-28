using System.IO;
using Tunnel.App.Install;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Control;

namespace Tunnel.App.Tests.Fakes;

public static class Status
{
    public static StatusDto Make(BypassState state = BypassState.On, Health health = Health.Green, StatusReason reason = StatusReason.Ok,
        bool enabled = true, bool discordRunning = true, string? strategy = "general (ALT2)", ProbeProgress? probe = null,
        IReadOnlyList<ConflictInfo>? conflicts = null, int? ping = 42) =>
        new(StatusDto.ZapretMode, state, health, reason, enabled, null, strategy, [], probe, ping, VoiceState.None,
            conflicts ?? [], new UpdateInfo(UpdateState.Idle, null), new SettingsDto(true, true, UpdateMode.Offer), "1.10.4", "1.0.0", discordRunning);
}

/// <summary>Scripted service: conflicts until stopped, a probe that reports 3 steps through status events.</summary>
public sealed class FakeControlClient(Journal j) : IControlClient
{
    public List<ConflictInfo> Conflicts { get; } = [];
    public List<string> Sent { get; } = [];
    public StatusDto Current { get; set; } = Status.Make();
    public bool FailConnect { get; set; }
    public bool ProbeNeverEnds { get; set; }
    public string? FailCommandCode { get; set; }
    public string DiagnosticsZip { get; set; } = @"C:\ProgramData\Tunnel\diagnostics\tunnel-diagnostics.zip";
    public bool Disposed { get; private set; }

    public event Action<StatusDto>? StatusReceived;
    public event Action? Disconnected;

    public Task ConnectAsync(TimeSpan t, CancellationToken ct) =>
        FailConnect ? Task.FromException(new TimeoutException("no pipe")) : Task.CompletedTask;

    public Task<StatusDto> GetStatusAsync(CancellationToken ct)
    {
        j.Add("status");
        Sent.Add(Commands.GetStatus);
        return Task.FromResult(Current = Current with { Conflicts = Conflicts.ToList() });
    }

    public Task<StatusDto> SendAsync(string cmd, object? args, CancellationToken ct)
    {
        Sent.Add(cmd);
        if (FailCommandCode is not null)
            return Task.FromException<StatusDto>(new CommandException(FailCommandCode, "refused"));
        switch (cmd)
        {
            case Commands.StartProbe:
                j.Add("probe");
                Current = Current with { State = BypassState.Probing, Probe = new ProbeProgress(true, 0, 3, "general") };
                if (!ProbeNeverEnds)
                {
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(10);
                        for (var i = 1; i < 3; i++)
                            Raise(Current with { Probe = new ProbeProgress(true, i, 3, "s" + i) });
                        Raise(Current = Current with { State = BypassState.On, Probe = null, Strategy = "general (ALT3)" });
                    });
                }
                return Task.FromResult(Current);
            case Commands.StopConflict:
                j.Add("stopConflict");
                Conflicts.RemoveAll(c => c.Id == ((StopConflictArgs)args!).ConflictId);
                return Task.FromResult(Current = Current with { Conflicts = Conflicts.ToList() });
            case Commands.SetEnabled:
                var on = ((SetEnabledArgs)args!).Enabled;
                return Task.FromResult(Current = Current with { Enabled = on, State = on ? BypassState.On : BypassState.Off,
                    Reason = on ? StatusReason.Ok : StatusReason.ManualOff });
            default:
                return Task.FromResult(Current);
        }
    }

    public Task<string> BuildDiagnosticsAsync(CancellationToken ct)
    {
        Sent.Add(Commands.BuildDiagnostics);
        return FailCommandCode is not null
            ? Task.FromException<string>(new CommandException(FailCommandCode, "refused"))
            : Task.FromResult(DiagnosticsZip);
    }

    public void Raise(StatusDto s) => StatusReceived?.Invoke(s);

    public void Drop() => Disconnected?.Invoke();

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }
}
