using Tunnel.Contracts.Protocol;
using Tunnel.Platform.Users;

namespace Tunnel.App.Install;

/// <param name="User">The signed-in interactive user (never the elevating admin's own profile, spec 7.1).</param>
/// <param name="CloseDiscordConfirmed">The user agreed to close that user's running Discord.</param>
public sealed record InstallOptions(InteractiveUserInfo User, IReadOnlyCollection<DiscordVariant> Variants, bool AddDefenderExclusion, bool CloseDiscordConfirmed);

public sealed record InstallProgress(InstallStep Step, ProbeProgress? Probe, string? Detail);

/// <param name="Ok">The install finished (warnings allowed).</param>
/// <param name="Conflicts">Non-empty with <see cref="InstallErrors.Conflicts"/>: the install paused before the probe.</param>
/// <param name="Warnings">Codes from <see cref="InstallWarnings"/> (some with a suffix after the prefix).</param>
/// <param name="Error">A code from <see cref="InstallErrors"/>, null when <see cref="Ok"/>.</param>
/// <param name="Detail">The technical reason behind <see cref="Error"/> ("ExceptionType: message"), shown under the friendly text.</param>
public sealed record InstallResult(bool Ok, IReadOnlyList<ConflictInfo> Conflicts, string? BestStrategy, IReadOnlyList<string> Warnings, string? Error,
    string? Detail = null)
{
    public bool Paused => Error == InstallErrors.Conflicts;
}

public static class InstallErrors
{
    public const string DiscordRunning = "discordRunning", NoVariants = "noVariants", FolderAcl = "folderAcl",
        FolderNotClean = "folderNotClean", Payload = "payload", CopyFailed = "copyFailed", ModInstall = "modInstall",
        Config = "config", Service = "service", Conflicts = "conflicts", Cancelled = "cancelled", NotStarted = "notStarted";

    /// <summary>Prefix: an exception no step foresaw; the rest is "ExceptionType: message" for the owner.</summary>
    public const string Unexpected = "unexpected:";
}

public static class InstallWarnings
{
    public const string DefenderUnavailable = "defenderUnavailable", ServiceNotResponding = "serviceNotResponding",
        ProbeTimeout = "probeTimeout", ShortcutFailed = "shortcutFailed", NothingPatched = "nothingPatched";

    /// <summary>Prefixes: followed by an error code, a variant name or a path.</summary>
    public const string ProbeFailed = "probeFailed:", LaunchFailed = "launchFailed:", PatchError = "patchError:",
        Vencord = "vencord:", Foreign = "foreign:", PatchNotAsUser = "patchNotAsUser";
}
