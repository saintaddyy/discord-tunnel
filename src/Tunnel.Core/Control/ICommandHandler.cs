using Tunnel.Contracts.Protocol;

namespace Tunnel.Core.Control;

/// <summary>
/// Executes the fixed command set for the control pipe (implemented by the service host, M10).
/// The pipe server has already checked that <c>request.Cmd</c> is known, allowed for the client's kind and not rate-limited.
/// Calls may overlap, also for one client (a probe runs while the same client reports probe results).
/// </summary>
public interface ICommandHandler
{
    /// <summary>Returns the reply's <c>result</c> (serialized with <c>TunnelJson.Options</c>; null = absent). Throws <see cref="CommandException"/> to refuse.</summary>
    Task<object?> HandleAsync(ClientInfo client, PipeRequest request, CancellationToken ct);

    void OnConnected(ClientInfo client);

    void OnDisconnected(ClientInfo client);
}
