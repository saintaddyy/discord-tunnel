namespace Tunnel.Platform.Pipes;

/// <summary>The control pipe could not be created as first instance: someone else owns the name (spec 7.2: an error, never "join").</summary>
public sealed class PipeNameTakenException(string pipeName, Exception? inner)
    : IOException($@"Pipe name \\.\pipe\{pipeName} is already taken", inner)
{
    public string PipeName { get; } = pipeName;
}
