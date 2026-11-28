namespace Tunnel.Contracts;

public static class TunnelConstants
{
    public const string PipeName = "Tunnel";
    public const string ServiceName = "TunnelService";

    /// <summary>
    /// Never plain "Tunnel": Windows has a driver whose key name is <c>tunnel</c> (tunnel.sys), and the Service Control Manager
    /// refuses a display name that is another entry's key name or display name (ERROR_DUPLICATE_SERVICE_NAME, 1078).
    /// </summary>
    public const string ServiceDisplayName = "Tunnel for Discord";

    /// <summary>Trailing marker of the line Tunnel prepends to Discord's core-module index.js.</summary>
    public const string PatchMarker = "// tunnel";
    public const string StockIndexLine = "module.exports = require('./core.asar');";

    public const string FlowsealRepo = "Flowseal/zapret-discord-youtube";
    public const string FlowsealLatestReleaseApi = "https://api.github.com/repos/Flowseal/zapret-discord-youtube/releases/latest";

    /// <summary>
    /// Where the service reads the owner's <c>approved-versions.json</c>: the copy on <c>main</c> of the project repository
    /// <c>saintaddyy/discord-tunnel</c>, set by the owner (README, "Approved zapret versions").
    /// An empty or invalid value (builds made before this address was set) = updates are not configured: the service makes no
    /// update request at all (neither to Flowseal's releases nor to any list) and the panel says so (<c>UpdateState.NotConfigured</c>).
    /// Never write a placeholder address here: whoever controls that address decides which zapret versions the service installs.
    /// Read it through <c>Tunnel.Core.Updates.UpdateSource</c>.
    /// </summary>
    public const string ApprovedVersionsUrl = "https://raw.githubusercontent.com/saintaddyy/discord-tunnel/main/approved-versions.json";

    public static readonly IReadOnlyList<string> DiscordImageNames = ["Discord.exe", "DiscordPTB.exe", "DiscordCanary.exe"];
    public static readonly IReadOnlyList<string> DiscordFolderNames = ["Discord", "DiscordPTB", "DiscordCanary"];

    /// <summary>Hardcoded, never extended at runtime (spec 7.1).</summary>
    public static readonly IReadOnlyList<string> ConflictServiceNames = ["zapret", "GoodbyeDPI", "discordfix_zapret", "winws1", "winws2"];
    public static readonly IReadOnlyList<string> ConflictProcessNames = ["winws.exe", "winws2.exe"];

    public const string WinDivertServiceName = "WinDivert";
    public const string HostlistFileName = "tunnel-discord.txt";

    /// <summary>GameFilter disabled = dummy port 12 (spec 5).</summary>
    public const string GameFilterDisabledPort = "12";

    public const string ModVersion = "1.0.0";
}
