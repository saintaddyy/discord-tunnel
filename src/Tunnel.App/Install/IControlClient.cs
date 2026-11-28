using Tunnel.Contracts.Protocol;

namespace Tunnel.App.Install;

/// <summary>The app's view of the control pipe. Failed commands throw <c>Tunnel.Core.Control.CommandException</c> (pipe error code).</summary>
public interface IControlClient : IAsyncDisposable
{
    Task ConnectAsync(TimeSpan timeout, CancellationToken ct);

    Task<StatusDto> GetStatusAsync(CancellationToken ct);

    /// <summary>Only commands whose reply is a <see cref="StatusDto"/> (M0 reply table).</summary>
    Task<StatusDto> SendAsync(string cmd, object? args, CancellationToken ct);

    /// <summary>The zip path of <see cref="DiagnosticsResult"/>.</summary>
    Task<string> BuildDiagnosticsAsync(CancellationToken ct);

    /// <summary>Raised on a pipe thread; UI code marshals it to the dispatcher.</summary>
    event Action<StatusDto>? StatusReceived;

    /// <summary>The service went away (stopped, restarted).</summary>
    event Action? Disconnected;
}
