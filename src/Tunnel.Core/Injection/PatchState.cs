namespace Tunnel.Core.Injection;

/// <summary>What a Discord core-module <c>index.js</c> looks like to Tunnel (spec 7.3).</summary>
public enum PatchState
{
    /// <summary>Only the stock line (BOM / trailing newline allowed).</summary>
    Stock,

    /// <summary>Our line for the expected loader path, then the stock content.</summary>
    PatchedCurrent,

    /// <summary>Our line for a different loader path (another profile, moved folder), then the stock content.</summary>
    PatchedOther,

    /// <summary>Anything else (BetterDiscord, a future Discord change): never patched.</summary>
    Foreign,
}
