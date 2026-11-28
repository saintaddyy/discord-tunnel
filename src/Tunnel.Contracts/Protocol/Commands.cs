using System.Collections.Frozen;

namespace Tunnel.Contracts.Protocol;

/// <summary>The fixed command set (spec 7.2). No command accepts a path, URL, command line, service name or file content.</summary>
public static class Commands
{
    public const string Hello = "hello", GetStatus = "getStatus", SetEnabled = "setEnabled",
        SelectStrategy = "selectStrategy", StartProbe = "startProbe", SetSetting = "setSetting", CheckUpdate = "checkUpdate",
        InstallUpdate = "installUpdate", BuildDiagnostics = "buildDiagnostics", StopConflict = "stopConflict",
        ReportVoice = "reportVoice", ReportProbeResult = "reportProbeResult";

    public static readonly IReadOnlySet<string> All = new[]
    {
        Hello, GetStatus, SetEnabled, SelectStrategy, StartProbe, SetSetting, CheckUpdate,
        InstallUpdate, BuildDiagnostics, StopConflict, ReportVoice, ReportProbeResult,
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>Only <see cref="ClientKind.Discord"/> may send these; any other client gets <see cref="ErrorCodes.NotAllowed"/>.</summary>
    public static readonly IReadOnlySet<string> DiscordOnly =
        new[] { Hello, ReportVoice, ReportProbeResult }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>
    /// The only commands the unelevated Tunnel window (<see cref="ClientKind.App"/>) may send: status, on/off, diagnostics
    /// (owner decision 1, spec 11.1 Q8). Anything else from an App client gets <see cref="ErrorCodes.NotAllowed"/>;
    /// Install / Repair / Uninstall run in the elevated (runas) Tunnel.exe, which connects as <see cref="ClientKind.Installer"/>.
    /// </summary>
    public static readonly IReadOnlySet<string> AppAllowed =
        new[] { GetStatus, SetEnabled, BuildDiagnostics }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>True when a client of <paramref name="kind"/> may send <paramref name="cmd"/>.</summary>
    public static bool IsAllowed(ClientKind kind, string cmd) => kind switch
    {
        ClientKind.Discord => All.Contains(cmd),
        ClientKind.Installer => All.Contains(cmd) && !DiscordOnly.Contains(cmd),
        ClientKind.App => AppAllowed.Contains(cmd),
        _ => false,
    };
}

public static class Events
{
    public const string Status = "status", ProbeRequest = "probeRequest";
}
