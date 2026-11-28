namespace Tunnel.Platform.Zapret;

/// <summary><paramref name="ImagePath"/> is null when the process cannot be opened (protected, access denied, exited).</summary>
public sealed record ProcessEntry(int Pid, string Name, string? ImagePath);

public interface IProcessQuery
{
    /// <summary><paramref name="imageName"/> with extension, e.g. <c>winws.exe</c>.</summary>
    IReadOnlyList<ProcessEntry> ByName(string imageName);

    void Kill(int pid);
}
