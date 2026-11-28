using Tunnel.Contracts;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Control;

namespace Tunnel.Platform.Pipes;

/// <summary>
/// Client check of the control pipe (spec 7.2, owner decision 1). "A speed bump, not a boundary": a same-user program can
/// still patch Discord; the fixed command set is what limits it. In order:
/// <list type="number">
/// <item>image named Discord.exe / DiscordPTB.exe / DiscordCanary.exe under one of <paramref name="registeredDiscordRoots"/> → <see cref="ClientKind.Discord"/>;</item>
/// <item>elevated administrator → <see cref="ClientKind.Installer"/>;</item>
/// <item>image path equal to <paramref name="appExePath"/> (production: <c>TunnelPaths.Default.AppExe</c>, inside the admin-only folder) → <see cref="ClientKind.App"/>;</item>
/// <item>anything else (or an unreadable process) → null.</item>
/// </list>
/// </summary>
public sealed class ClientAuthorizer(Func<IReadOnlyList<string>> registeredDiscordRoots, string appExePath) : IClientAuthorizer
{
    public ClientInfo? Authorize(string connectionId, int pid)
    {
        var image = ProcessIdentity.ImagePath(pid);
        if (image is null)
            return null;

        if (IsDiscord(image))
            return new ClientInfo(connectionId, pid, ClientKind.Discord, ProcessIdentity.UserSid(pid)?.Value);
        if (ProcessIdentity.IsElevatedAdmin(pid))
            return new ClientInfo(connectionId, pid, ClientKind.Installer, ProcessIdentity.UserSid(pid)?.Value);
        if (string.Equals(image, appExePath, StringComparison.OrdinalIgnoreCase))
            return new ClientInfo(connectionId, pid, ClientKind.App, ProcessIdentity.UserSid(pid)?.Value);
        return null;
    }

    private bool IsDiscord(string image)
    {
        var name = Path.GetFileName(image);
        if (!TunnelConstants.DiscordImageNames.Contains(name, StringComparer.OrdinalIgnoreCase))
            return false;

        IReadOnlyList<string> roots;
        try
        {
            roots = registeredDiscordRoots();
        }
        catch (Exception)
        {
            return false;   // config unreadable: no registered Discord folders
        }

        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root))
                continue;
            var prefix = root.TrimEnd('\\', '/') + @"\";
            if (prefix.Length > 1 && image.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
