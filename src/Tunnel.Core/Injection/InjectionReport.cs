namespace Tunnel.Core.Injection;

public enum FileOutcome { Patched, AlreadyPatched, Unpatched, NotPatched, SkippedForeign, Error }

public sealed record FileResult(string Path, FileOutcome Outcome, string? Detail);

/// <summary>Result of one patch / unpatch pass. Warnings: <c>vencord:&lt;variant&gt;</c>, <c>foreign:&lt;path&gt;</c>.</summary>
public sealed record InjectionReport(IReadOnlyList<FileResult> Files, IReadOnlyList<string> Warnings);
