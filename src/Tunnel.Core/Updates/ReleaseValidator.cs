using Tunnel.Core.Abstractions;

namespace Tunnel.Core.Updates;

public sealed record ValidationResult(bool Ok, bool NeedsNewerTunnel, string? Error)
{
    public static ValidationResult Success { get; } = new(true, false, null);

    public static ValidationResult Fail(string error) => new(false, false, error);
}

/// <summary>Checks an extracted zapret version folder before it may become active.</summary>
public static class ReleaseValidator
{
    private static readonly string[] RequiredFiles = [@"bin\WinDivert.dll", @"bin\WinDivert64.sys", @"lists\list-general.txt"];

    public static ValidationResult Validate(string versionDir, IStrategyCatalog catalog, IAuthenticodeVerifier verifier)
    {
        foreach (var rel in RequiredFiles)
        {
            if (!File.Exists(Path.Combine(versionDir, rel)))
                return ValidationResult.Fail($"Release is missing {rel}");
        }

        var bin = Path.Combine(versionDir, "bin");
        if (Directory.GetFiles(bin, "winws*.exe", SearchOption.TopDirectoryOnly).Length == 0)
            return ValidationResult.Fail(@"Release has no bin\winws*.exe");

        if (!verifier.IsValid(Path.Combine(bin, "WinDivert64.sys")))
            return ValidationResult.Fail(@"bin\WinDivert64.sys has no valid signature");

        IReadOnlyList<StrategyInfo> strategies;
        try
        {
            strategies = catalog.Load(versionDir, new HostlistOptions(false));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or FormatException)
        {
            return ValidationResult.Fail("Strategy files could not be read: " + e.Message);
        }

        return strategies.Any(s => s.Supported)
            ? ValidationResult.Success
            : new ValidationResult(false, true, "No supported strategy in this release: it needs a newer Tunnel");
    }
}
