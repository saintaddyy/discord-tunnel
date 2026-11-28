namespace Tunnel.Core.Control;

/// <summary>A refused command. <see cref="Code"/> is one of <c>ErrorCodes</c>; the message travels to the client.</summary>
public sealed class CommandException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}
