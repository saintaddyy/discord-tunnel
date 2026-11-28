using System.Text.Json;
using Tunnel.Contracts.Protocol;

namespace Tunnel.Core.Injection;

/// <summary>
/// Patches / unpatches every core-module <c>index.js</c> of a user's Discord installs (spec 7.3, 7.4).
/// Callers run this while impersonating the owning user (spec 7.2); it never follows a symlinked <c>index.js</c>.
/// </summary>
public static class Injector
{
    public const string TempSuffix = ".tunnel-tmp";

    public static InjectionReport PatchAll(string localAppData, string loaderPath, IReadOnlyCollection<DiscordVariant> variants)
    {
        ArgumentException.ThrowIfNullOrEmpty(loaderPath);
        var files = new List<FileResult>();
        var warnings = new List<string>();
        foreach (var install in DiscordLocator.Find(localAppData).Where(i => variants.Contains(i.Variant)))
        {
            if (install.VencordDetected)
                warnings.Add("vencord:" + VariantName(install.Variant));
            foreach (var file in install.IndexFiles)
                files.Add(Process(file, c => IndexJsPatcher.Classify(c, loaderPath) switch
                {
                    PatchState.PatchedCurrent => (FileOutcome.AlreadyPatched, null),
                    PatchState.Foreign => (FileOutcome.SkippedForeign, null),
                    _ => (FileOutcome.Patched, IndexJsPatcher.Patch(c, loaderPath)),
                }, warnings));
        }
        return new InjectionReport(files, warnings);
    }

    /// <summary>Removes Tunnel's line from every index.js of every variant found.</summary>
    public static InjectionReport UnpatchAll(string localAppData)
    {
        var files = new List<FileResult>();
        var warnings = new List<string>();
        foreach (var install in DiscordLocator.Find(localAppData))
        {
            foreach (var file in install.IndexFiles)
                files.Add(Process(file, c =>
                {
                    var unpatched = IndexJsPatcher.Unpatch(c);
                    if (!ReferenceEquals(unpatched, c))
                        return (FileOutcome.Unpatched, unpatched);
                    // Not ours: "x" is never our loader path, so the classifier only tells stock from foreign here.
                    return IndexJsPatcher.Classify(c, "x") == PatchState.Stock
                        ? (FileOutcome.NotPatched, null)
                        : (FileOutcome.SkippedForeign, null);
                }, warnings));
        }
        return new InjectionReport(files, warnings);
    }

    private static string VariantName(DiscordVariant v) => JsonNamingPolicy.CamelCase.ConvertName(v.ToString());

    /// <param name="decide">Returns the outcome and, when the file must change, its new content.</param>
    private static FileResult Process(string path, Func<byte[], (FileOutcome Outcome, byte[]? NewContent)> decide, List<string> warnings)
    {
        var tmp = path + TempSuffix;
        try
        {
            EnsureRegularFile(path);
            var content = File.ReadAllBytes(path);
            var (outcome, newContent) = decide(content);
            if (newContent is not null)
            {
                // Discord's updater may have replaced the file since the scan: re-read and re-decide right before writing.
                var current = File.ReadAllBytes(path);
                if (!current.AsSpan().SequenceEqual(content))
                    (outcome, newContent) = decide(current);
            }
            if (outcome == FileOutcome.SkippedForeign)
                warnings.Add("foreign:" + path);
            if (newContent is null)
                return new FileResult(path, outcome, null);

            // A leftover or planted temp name goes first (a link is removed as a link), and the file is created new: the write
            // never lands on whatever such a name pointed at. Flushed to disk before the rename, so a power loss right after
            // it cannot leave Discord with an empty index.js.
            TryDelete(tmp);
            using (var output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                output.Write(newContent);
                output.Flush(flushToDisk: true);
            }
            EnsureRegularFile(path);
            File.Move(tmp, path, overwrite: true);
            return new FileResult(path, outcome, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            TryDelete(tmp);
            return new FileResult(path, FileOutcome.Error, e.Message);
        }
    }

    private static void EnsureRegularFile(string path) => EnsureRegularFile(path, File.GetAttributes(path));

    /// <summary>Throws for a reparse point (symlink) or a directory. Split from the file read so it is testable without symlink rights.</summary>
    internal static void EnsureRegularFile(string path, FileAttributes attributes)
    {
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"'{path}' is a reparse point (symlink); not writing through it.");
        if ((attributes & FileAttributes.Directory) != 0)
            throw new IOException($"'{path}' is a directory.");
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}
