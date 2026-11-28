using System.Text.Json;

namespace Tunnel.Contracts.Protocol;

// One JSON object per line (NDJSON) on \\.\pipe\Tunnel, serialized with TunnelJson.Options.

/// <summary>Client to service. <see cref="Args"/> deserializes to the command's *Args record.</summary>
public sealed record PipeRequest(int Id, string Cmd, JsonElement? Args);

public sealed record PipeError(string Code, string Message);

/// <summary>
/// Service to client, same <see cref="Id"/> as the request. Result: StatusDto for hello, getStatus, setEnabled, selectStrategy,
/// startProbe, setSetting, checkUpdate, installUpdate, stopConflict; DiagnosticsResult for buildDiagnostics;
/// absent for reportVoice and reportProbeResult.
/// </summary>
public sealed record PipeReply(int Id, bool Ok, JsonElement? Result, PipeError? Error);

/// <summary>Service to client, unsolicited. status: StatusDto (all clients); probeRequest: ProbeRequestDto (Discord clients only).</summary>
public sealed record PipeEvent(string Event, JsonElement Data);
