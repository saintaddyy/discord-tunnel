namespace Tunnel.Core.Probing;

/// <summary>The checker cannot run checks at all (mod disconnected / did not reply in time); the prober switches to its fallback.</summary>
public sealed class ProbeCheckerUnavailableException : Exception
{
    public ProbeCheckerUnavailableException(string message) : base(message) { }

    public ProbeCheckerUnavailableException(string message, Exception inner) : base(message, inner) { }
}
