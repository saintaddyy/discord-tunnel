using Tunnel.Contracts.Protocol;
using Tunnel.Platform.Users;

namespace Tunnel.App.SystemActions;

/// <summary>Starts Discord as the signed-in user, un-elevated (spec 7.4), never as a child of the elevated installer.</summary>
public interface IDiscordLauncher
{
    /// <summary>False when the variant's shortcut / Update.exe is missing or the start failed.</summary>
    bool Launch(InteractiveUserInfo user, DiscordVariant v);
}

public enum LaunchKind
{
    /// <summary>The installer was elevated from the same account: the running shell opens the Start-menu shortcut un-elevated.</summary>
    ShellAsSameUser,

    /// <summary>Elevated as a different admin: <c>Update.exe --processStart</c> with the user's own (explorer) token.</summary>
    UserToken,
}

public sealed record LaunchPlan(LaunchKind Kind, string FileName, IReadOnlyList<string> Arguments, string? WorkingDirectory);
