using Tunnel.Core.Control;

namespace Tunnel.Platform.Pipes;

/// <summary>Decides who a pipe client is from its PID. Null = refuse (the server disconnects without a reply).</summary>
public interface IClientAuthorizer
{
    ClientInfo? Authorize(string connectionId, int pid);
}
