namespace Tunnel.Core.Updates;

/// <summary>The latest flowseal release: normalized version and its single <c>.zip</c> asset on github.com.</summary>
public sealed record ReleaseInfo(string Version, string AssetName, Uri AssetUrl);
