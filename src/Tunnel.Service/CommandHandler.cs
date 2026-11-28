using System.Text.Json;
using Tunnel.Contracts;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Control;
using Tunnel.Core.Diagnostics;

namespace Tunnel.Service;

/// <summary>
/// The fixed command set of the control pipe (spec 7.2). Checks, in order: the client kind may send the command (defense in
/// depth behind the pipe server), the arguments parse strictly (<see cref="TunnelJson.Options"/>; missing / null / mistyped →
/// badRequest), their meaning (known ids, setting kinds); state-dependent refusals (callActive, busy, conflict,
/// discordNotRunning, notAvailable) come from the controller. Results follow the M0 reply table: <see cref="StatusDto"/>,
/// <see cref="DiagnosticsResult"/> for buildDiagnostics, null for reportVoice / reportProbeResult.
/// </summary>
public sealed class CommandHandler(TunnelController c, DiagnosticsBuilder diag) : ICommandHandler
{
    public async Task<object?> HandleAsync(ClientInfo client, PipeRequest request, CancellationToken ct)
    {
        var cmd = request.Cmd;
        if (!Commands.All.Contains(cmd))
            throw new CommandException(ErrorCodes.UnknownCommand, "Unknown command");
        if (!Commands.IsAllowed(client.Kind, cmd))
            throw new CommandException(ErrorCodes.NotAllowed, "Not allowed for this client");

        switch (cmd)
        {
            case Commands.Hello:
                c.OnModConnected(client.ConnectionId, Args<HelloArgs>(request));
                return await c.GetStatusAsync().ConfigureAwait(false);

            case Commands.GetStatus:
                return await c.GetStatusAsync().ConfigureAwait(false);

            case Commands.SetEnabled:
                return await c.SetEnabledAsync(Args<SetEnabledArgs>(request).Enabled).ConfigureAwait(false);

            case Commands.SelectStrategy:
            {
                var id = Args<SelectStrategyArgs>(request).StrategyId;
                if (!c.Status.Strategies.Any(s => s.Supported && s.Id == id))
                    throw new CommandException(ErrorCodes.UnknownStrategy, "Unknown or unsupported strategy");
                return await c.SelectStrategyAsync(id).ConfigureAwait(false);
            }

            case Commands.StartProbe:
                return await c.StartProbeAsync(Args<StartProbeArgs>(request).ConfirmDuringCall).ConfigureAwait(false);

            case Commands.SetSetting:
            {
                var a = Args<SetSettingArgs>(request);
                var ok = a.Key switch
                {
                    "autoOn" or "failover" => a.Value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                    "updateMode" => a.Value.ValueKind == JsonValueKind.String && a.Value.GetString() is "offer" or "auto",
                    _ => false,
                };
                if (!ok)
                    throw new CommandException(ErrorCodes.BadRequest, "Unknown setting or bad value");
                return await c.SetSettingAsync(a.Key, a.Value).ConfigureAwait(false);
            }

            case Commands.CheckUpdate:
                return await c.CheckUpdateAsync().ConfigureAwait(false);

            case Commands.InstallUpdate:
                return await c.InstallUpdateAsync().ConfigureAwait(false);

            case Commands.BuildDiagnostics:
                return new DiagnosticsResult(await diag.BuildAsync(ct).ConfigureAwait(false));

            case Commands.StopConflict:
            {
                var id = Args<StopConflictArgs>(request).ConflictId;
                if (!c.Status.Conflicts.Any(x => x.Id == id))
                    throw new CommandException(ErrorCodes.BadRequest, "Unknown conflict id");
                return await c.StopConflictAsync(id).ConfigureAwait(false);
            }

            case Commands.ReportVoice:
                c.OnVoice(Args<VoiceReportArgs>(request));
                return null;

            case Commands.ReportProbeResult:
            {
                var a = Args<ProbeResultArgs>(request);
                c.OnProbeResult(a with { Checks = [.. a.Checks.Where(x => x is not null)] });
                return null;
            }

            default:
                throw new CommandException(ErrorCodes.UnknownCommand, "Unknown command");
        }
    }

    public void OnConnected(ClientInfo client)
    {
        if (client.Kind == ClientKind.Discord)
            c.OnModClientConnected(client.ConnectionId);
    }

    public void OnDisconnected(ClientInfo client)
    {
        if (client.Kind == ClientKind.Discord)
            c.OnModDisconnected(client.ConnectionId);
    }

    private static T Args<T>(PipeRequest request) where T : class
    {
        if (request.Args is not { ValueKind: JsonValueKind.Object } args)
            throw new CommandException(ErrorCodes.BadRequest, "Arguments missing");
        try
        {
            return args.Deserialize<T>(TunnelJson.Options) ?? throw new CommandException(ErrorCodes.BadRequest, "Arguments missing");
        }
        catch (JsonException)
        {
            throw new CommandException(ErrorCodes.BadRequest, "Malformed arguments");
        }
    }
}
