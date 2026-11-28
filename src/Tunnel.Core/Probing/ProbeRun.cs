using Tunnel.Contracts.Config;
using Tunnel.Contracts.Protocol;

namespace Tunnel.Core.Probing;

/// <summary>
/// Outcome of a full probe. <see cref="Abort"/> is NoInternet / DnsProblem (baseline) or FilesMissing / Conflict (a start failure
/// that every strategy would hit); <see cref="Best"/> is the fastest <c>Ok</c> strategy, and always null when the probe aborted.
/// </summary>
public sealed record ProbeRun(ProbeReport Report, StatusReason? Abort, string? Best);
