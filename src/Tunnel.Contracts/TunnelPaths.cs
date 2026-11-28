namespace Tunnel.Contracts;

/// <summary>Service data layout under <see cref="Root"/> (default <c>%ProgramData%\Tunnel</c>).</summary>
public sealed record TunnelPaths(string Root)
{
    public static TunnelPaths Default { get; } =
        new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Tunnel"));

    public string ConfigFile => Path.Combine(Root, "config.json");
    public string StateFile => Path.Combine(Root, "state.json");
    public string ZapretDir => Path.Combine(Root, "zapret");
    public string LogsDir => Path.Combine(Root, "logs");
    public string DiagnosticsDir => Path.Combine(Root, "diagnostics");
    public string BinDir => Path.Combine(Root, "bin");
    public string ServiceExe => Path.Combine(BinDir, "TunnelService.exe");

    /// <summary>Installed copy of Tunnel.exe (the unelevated Tunnel window runs from here).</summary>
    public string AppExe => Path.Combine(Root, "Tunnel.exe");

    /// <summary><c>zapret\&lt;version&gt;</c>; throws unless <paramref name="version"/> is a plain folder name.</summary>
    public string VersionDir(string version)
    {
        if (!IsSafeVersion(version))
            throw new ArgumentException($"Unsafe zapret version name: '{version}'", nameof(version));
        return Path.Combine(ZapretDir, version);
    }

    /// <summary><c>^[0-9A-Za-z._-]{1,32}$</c> and not <c>.</c> / <c>..</c>.</summary>
    public static bool IsSafeVersion(string? version)
    {
        if (string.IsNullOrEmpty(version) || version.Length > 32 || version is "." or "..")
            return false;
        foreach (var c in version)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'))
                return false;
        }
        return true;
    }

    /// <summary>Per-Windows-user paths (mod folder under the user's <c>%LOCALAPPDATA%</c>).</summary>
    public static class User
    {
        public static string ModDir(string localAppData) => Path.Combine(localAppData, "Tunnel", "mod");
        public static string LoaderPath(string localAppData) => Path.Combine(ModDir(localAppData), "loader.js");
    }
}
