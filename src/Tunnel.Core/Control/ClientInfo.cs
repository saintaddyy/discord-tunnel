using Tunnel.Contracts.Protocol;

namespace Tunnel.Core.Control;

/// <summary>One authorized pipe connection. <see cref="Sid"/> is the Windows user of the client process (null when unreadable).</summary>
public sealed record ClientInfo(string ConnectionId, int Pid, ClientKind Kind, string? Sid);
