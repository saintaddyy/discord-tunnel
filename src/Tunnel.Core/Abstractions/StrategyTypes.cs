namespace Tunnel.Core.Abstractions;

/// <summary>How to start winws for one strategy: never via the .bat, always ArgumentList, working directory bin\ (spec 7.1).</summary>
public sealed record WinwsLaunch(string ExePath, IReadOnlyList<string> Arguments, string WorkingDirectory);

/// <summary>Id = .bat file name without extension, e.g. "general (ALT3)"; <see cref="Launch"/> is non-null iff <see cref="Supported"/>.</summary>
public sealed record StrategyInfo(string Id, string FileName, bool Supported, string? UnsupportedReason, WinwsLaunch? Launch);

public sealed record HostlistOptions(bool IncludeCloudflareEch);

public enum StartFailure { None, FilesMissing, ExitedEarly, Conflict, LaunchError }

public sealed record WinwsStartResult(bool Ok, StartFailure Failure, string? Detail);
