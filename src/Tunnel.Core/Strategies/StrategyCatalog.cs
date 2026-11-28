using System.Text;
using Tunnel.Core.Abstractions;

namespace Tunnel.Core.Strategies;

/// <summary>
/// Parses every strategy <c>.bat</c> of a zapret version folder into a <see cref="StrategyInfo"/>.
/// A bad file becomes "unsupported", never an exception; I/O errors on the folder itself propagate.
/// Does not write the hostlist (callers call <see cref="HostlistGenerator.Write"/>).
/// </summary>
public sealed class StrategyCatalog : IStrategyCatalog
{
    private const string ServiceBat = "service.bat";

    public IReadOnlyList<StrategyInfo> Load(string versionDir, HostlistOptions options)
    {
        var files = Directory.EnumerateFiles(versionDir, "*.bat", SearchOption.TopDirectoryOnly)
            .Where(f => Path.GetExtension(f).Equals(".bat", StringComparison.OrdinalIgnoreCase))
            .Where(f => !Path.GetFileName(f).Equals(ServiceBat, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var result = new List<StrategyInfo>();
        foreach (var file in files)
        {
            var info = LoadOne(file, versionDir);
            if (info is not null) result.Add(info);
        }
        return result
            .OrderBy(s => s.Id, NaturalStringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.FileName, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Null when the file has no winws start line (not a strategy).</summary>
    private static StrategyInfo? LoadOne(string file, string versionDir)
    {
        var fileName = Path.GetFileName(file);
        var id = Path.GetFileNameWithoutExtension(file);
        var stage = "read";
        try
        {
            var text = File.ReadAllText(file, Encoding.UTF8);
            stage = "parse";
            StrategyCommand cmd;
            try { cmd = StrategyCommandReader.Read(text); }
            catch (StrategyParseException e) when (e.Message == StrategyParseException.NoStartLine) { return null; }
            // Spec 7.1: unknown variables or paths outside the version folder anywhere in the command make the
            // strategy unsupported, also inside profiles the Discord-only transform would drop.
            stage = "validate";
            VariableExpander.ToLaunch(cmd, cmd.Args, versionDir);
            stage = "transform";
            var args = DiscordScopeTransform.Apply(cmd.Args);
            stage = "expand";
            var launch = VariableExpander.ToLaunch(cmd, args, versionDir);
            return new StrategyInfo(id, fileName, true, null, launch);
        }
        catch (Exception e) when (e is StrategyParseException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return new StrategyInfo(id, fileName, false, $"{stage}: {e.Message}", null);
        }
    }
}
