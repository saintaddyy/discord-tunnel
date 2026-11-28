using System.IO.Pipes;
using System.Security.Principal;

namespace Tunnel.Platform.Pipes;

/// <summary>
/// Client-side check that the process behind a connected pipe is the Tunnel service (used by <see cref="ControlPipeClient"/>).
/// <para>
/// The elevated installer can read the server's image path and compares it with the installed service exe. The unelevated
/// Tunnel window (owner decision 1) cannot: <c>OpenProcess</c> on a LocalSystem service process is refused with access denied
/// even for <c>PROCESS_QUERY_LIMITED_INFORMATION</c> (checked on Windows 11). It then falls back to facts it can read from its
/// own pipe handle: the server runs in session 0 and the pipe object is owned by SYSTEM or Administrators. Neither is
/// reachable for a program of a normal user that created the pipe name first (its pipe is owned by that user and lives in
/// that user's session).
/// </para>
/// </summary>
internal static class PipeServerCheck
{
    private static readonly SecurityIdentifier LocalSystem = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);

    public static bool IsExpectedServer(NamedPipeClientStream pipe, string expectedImage)
    {
        if (!PipeNative.GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var pid))
            return false;
        var image = ProcessIdentity.ImagePath((int)pid);
        return Decide(image, expectedImage, image is null ? ServerSessionId(pipe) : null, image is null ? Owner(pipe) : null);
    }

    /// <summary>
    /// Readable image path: it must be <paramref name="expectedImage"/>. Unreadable (<paramref name="image"/> null): session 0
    /// and a pipe owned by SYSTEM or Administrators.
    /// </summary>
    internal static bool Decide(string? image, string expectedImage, uint? serverSessionId, SecurityIdentifier? pipeOwner)
    {
        if (image is not null)
            return string.Equals(image, expectedImage, StringComparison.OrdinalIgnoreCase);
        return serverSessionId == 0 && pipeOwner is not null && (pipeOwner == LocalSystem || pipeOwner == Administrators);
    }

    internal static uint? ServerSessionId(NamedPipeClientStream pipe) =>
        PipeNative.GetNamedPipeServerSessionId(pipe.SafePipeHandle, out var id) ? id : null;

    /// <summary>Owner of the pipe object, or null when it cannot be read.</summary>
    internal static SecurityIdentifier? Owner(NamedPipeClientStream pipe)
    {
        try
        {
            return pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or InvalidOperationException or SystemException)
        {
            return null;
        }
    }
}
