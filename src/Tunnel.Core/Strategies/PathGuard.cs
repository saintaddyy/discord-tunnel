namespace Tunnel.Core.Strategies;

/// <summary>Ensures a strategy path stays inside the zapret version folder.</summary>
public static class PathGuard
{
    public static void EnsureInside(string candidatePath, string versionDir)
    {
        string full, root;
        try
        {
            full = Path.GetFullPath(candidatePath);
            root = Path.GetFullPath(versionDir).TrimEnd('\\', '/') + "\\";
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new StrategyParseException("invalid path");
        }
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            throw new StrategyParseException("path outside version folder");
    }
}
