using System.Text;
using System.Text.RegularExpressions;
using Tunnel.Contracts;
using Tunnel.Core.Abstractions;

namespace Tunnel.Core.Strategies;

/// <summary>
/// Expands the known strategy variables only (<c>%~dp0</c>, <c>%BIN%</c>, <c>%LISTS%</c>, <c>%LUA%</c>,
/// <c>%GameFilter%</c>, <c>%GameFilterTCP%</c>, <c>%GameFilterUDP%</c>) and checks every path stays in the version folder.
/// </summary>
public static partial class VariableExpander
{
    private const string Dp0 = "%~dp0";
    private static readonly string[] FolderVariables = ["BIN", "LISTS", "LUA"];
    private static readonly string[] GameFilterVariables = ["GameFilter", "GameFilterTCP", "GameFilterUDP"];

    public static WinwsLaunch ToLaunch(StrategyCommand cmd, IReadOnlyList<string> transformedArgs, string versionDir)
    {
        var dir = Path.GetFullPath(versionDir).TrimEnd('\\', '/');
        var expander = new Expander(cmd.SetVariables, dir);

        var bin = expander.Folder("BIN");
        var workingDirectory = Path.GetFullPath(bin).TrimEnd('\\');
        const string binRef = "%BIN%";
        if (!cmd.ExeToken.StartsWith(binRef, StringComparison.OrdinalIgnoreCase) || !ExeName().IsMatch(cmd.ExeToken[binRef.Length..]))
            throw new StrategyParseException("program is not an exe in BIN: " + cmd.ExeToken);
        var exePath = Path.GetFullPath(Path.Combine(workingDirectory, cmd.ExeToken[binRef.Length..]));
        PathGuard.EnsureInside(exePath, dir);

        var args = transformedArgs.Select(expander.Arg).ToArray();
        return new WinwsLaunch(exePath, args, workingDirectory);
    }

    [GeneratedRegex("^[A-Za-z0-9_-]+\\.exe$", RegexOptions.CultureInvariant)]
    private static partial Regex ExeName();

    private sealed class Expander(IReadOnlyDictionary<string, string> setVariables, string dir)
    {
        public string Arg(string raw)
        {
            if (!ContainsFolderVariable(raw))
            {
                var expanded = Expand(raw);
                foreach (var value in Values(expanded))
                {
                    if (Path.IsPathRooted(value)) throw new StrategyParseException("absolute path: " + raw);
                    if (value.Contains('\\') || value.Contains('/')) throw new StrategyParseException("relative path: " + raw);
                }
                return expanded;
            }

            var at = raw.LastIndexOf('@');
            var eq = raw.IndexOf('=');
            var pathStart = at >= 0 ? at + 1 : eq >= 0 ? eq + 1 : -1;
            if (pathStart < 0) throw new StrategyParseException("unrecognised path argument: " + raw);
            var rawPrefix = raw[..pathStart];
            var rawPath = raw[pathStart..];
            if (ContainsFolderVariable(rawPrefix) || !StartsWithFolderVariable(rawPath))
                throw new StrategyParseException("unrecognised path argument: " + raw);

            var full = Path.GetFullPath(Expand(rawPath));
            PathGuard.EnsureInside(full, dir);
            return Expand(rawPrefix) + full;
        }

        /// <summary>Expanded folder variable value, e.g. <c>C:\…\1.10.4\bin\</c>; checked to be inside the version folder.</summary>
        public string Folder(string name)
        {
            var value = setVariables.FirstOrDefault(kv => kv.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value
                ?? throw new StrategyParseException("variable not set: " + name);
            if (!value.StartsWith(Dp0, StringComparison.OrdinalIgnoreCase) || value[Dp0.Length..].Contains('%'))
                throw new StrategyParseException("variable value not supported: " + name);
            var expanded = dir + "\\" + value[Dp0.Length..];
            PathGuard.EnsureInside(expanded, dir);
            return expanded;
        }

        private string Expand(string s)
        {
            var sb = new StringBuilder();
            var i = 0;
            while (i < s.Length)
            {
                if (s[i] != '%') { sb.Append(s[i++]); continue; }
                if (string.Compare(s, i, Dp0, 0, Dp0.Length, StringComparison.OrdinalIgnoreCase) == 0)
                {
                    sb.Append(dir).Append('\\');
                    i += Dp0.Length;
                    continue;
                }
                var end = s.IndexOf('%', i + 1);
                if (end < 0) throw new StrategyParseException("unknown variable: " + s[(i + 1)..]);
                var name = s[(i + 1)..end];
                if (GameFilterVariables.Contains(name, StringComparer.OrdinalIgnoreCase)) sb.Append(TunnelConstants.GameFilterDisabledPort);
                else if (FolderVariables.Contains(name, StringComparer.OrdinalIgnoreCase)) sb.Append(Folder(name));
                else throw new StrategyParseException("unknown variable: " + name);
                i = end + 1;
            }
            return sb.ToString();
        }

        private static IEnumerable<string> Values(string arg)
        {
            var eq = arg.IndexOf('=');
            yield return eq >= 0 ? arg[(eq + 1)..] : arg;
            var at = arg.LastIndexOf('@');
            if (at >= 0) yield return arg[(at + 1)..];
        }

        private static bool ContainsFolderVariable(string s) =>
            s.Contains(Dp0, StringComparison.OrdinalIgnoreCase) ||
            FolderVariables.Any(v => s.Contains('%' + v + '%', StringComparison.OrdinalIgnoreCase));

        private static bool StartsWithFolderVariable(string s) =>
            s.StartsWith(Dp0, StringComparison.OrdinalIgnoreCase) ||
            FolderVariables.Any(v => s.StartsWith('%' + v + '%', StringComparison.OrdinalIgnoreCase));
    }
}
