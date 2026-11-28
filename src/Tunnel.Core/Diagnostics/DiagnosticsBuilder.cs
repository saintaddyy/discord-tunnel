using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Tunnel.Contracts;

namespace Tunnel.Core.Diagnostics;

/// <summary>
/// Builds <c>Tunnel-diagnostics-yyyyMMddTHHmmss.zip</c> (UTC) in <see cref="TunnelPaths.DiagnosticsDir"/> and returns its full path.
/// Entries: <c>logs/&lt;file&gt;</c> for every <c>*.log</c> in <see cref="TunnelPaths.LogsDir"/> modified in the last 7 days,
/// <c>config.json</c>, <c>state.json</c>, <c>winws-output.txt</c>, <c>conflicts.txt</c>, <c>dns.txt</c>, <c>windivert.txt</c>,
/// <c>discord.txt</c>, <c>system.txt</c>. A part that cannot be read becomes <c>error: …</c> text; the zip is still produced.
/// Keeps only the newest 5 diagnostics zips. Writes nothing outside <see cref="TunnelPaths.DiagnosticsDir"/> (spec 7.1 / 7.2:
/// the SYSTEM service never writes into a user folder; the mod or the Tunnel window copies the zip to the Desktop).
/// </summary>
public sealed partial class DiagnosticsBuilder(TunnelPaths paths, IDiagnosticsSource source, TimeProvider time)
{
    public const int KeepZips = 5;
    public static readonly TimeSpan LogAge = TimeSpan.FromDays(7);

    /// <summary>Longest wait for the DNS part (a resolver that never answers must not hang the Diagnostics button); then <c>error: timeout</c>.</summary>
    public static readonly TimeSpan DnsTimeout = TimeSpan.FromSeconds(10);

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private readonly SemaphoreSlim gate = new(1, 1);

    [GeneratedRegex(@"^Tunnel-diagnostics-\d{8}T\d{6}\.zip$", RegexOptions.CultureInvariant)]
    private static partial Regex ZipName();

    public async Task<string> BuildAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var now = time.GetUtcNow();

            var texts = new List<(string Entry, string Text)>
            {
                ("winws-output.txt", Guard(source.WinwsOutput)),
                ("conflicts.txt", Guard(source.ConflictScan)),
                ("dns.txt", await GuardAsync(source.DnsCheckAsync, ct).ConfigureAwait(false)),
                ("windivert.txt", Guard(source.WinDivertState)),
                ("discord.txt", Guard(source.DiscordInstalls)),
                ("system.txt", Guard(source.SystemInfo)),
            };
            ct.ThrowIfCancellationRequested();

            Directory.CreateDirectory(paths.DiagnosticsDir);
            var name = $"Tunnel-diagnostics-{now.UtcDateTime.ToString("yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture)}.zip";
            var zipPath = Path.Combine(paths.DiagnosticsDir, name);
            var tmpPath = zipPath + ".tmp";

            try
            {
                using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
                using (var zip = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false, Utf8))
                {
                    AddLogs(zip, now);
                    AddBytes(zip, "config.json", ReadWhole(paths.ConfigFile));
                    AddBytes(zip, "state.json", ReadWhole(paths.StateFile));
                    foreach (var (entry, text) in texts)
                        AddBytes(zip, entry, Utf8.GetBytes(text));
                }
                File.Move(tmpPath, zipPath, overwrite: true);
            }
            catch
            {
                TryDelete(tmpPath);
                throw;
            }

            Prune();
            return zipPath;
        }
        finally
        {
            gate.Release();
        }
    }

    private void AddLogs(ZipArchive zip, DateTimeOffset now)
    {
        string[] files;
        try
        {
            if (!Directory.Exists(paths.LogsDir))
                return;
            files = Directory.GetFiles(paths.LogsDir, "*.log");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AddBytes(zip, "logs/error.txt", Utf8.GetBytes(ErrorText(e)));
            return;
        }

        var cutoff = (now - LogAge).UtcDateTime;
        foreach (var file in files.Order(StringComparer.OrdinalIgnoreCase))
        {
            // GetFiles("*.log") also matches "*.log*" for 3-letter extensions; keep exact ".log" only.
            if (!string.Equals(Path.GetExtension(file), ".log", StringComparison.OrdinalIgnoreCase))
                continue;
            try
            {
                if (File.GetLastWriteTimeUtc(file) < cutoff)
                    continue;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            AddBytes(zip, "logs/" + Path.GetFileName(file), ReadWhole(file));
        }
    }

    /// <summary>
    /// Reads the whole file in one go and closes it at once, sharing ReadWrite | Delete so the logger keeps writing and
    /// <c>JsonFileStore.Save</c> is blocked for as short as possible. Failure → <c>error: …</c> text.
    /// </summary>
    private static byte[] ReadWhole(string path)
    {
        try
        {
            using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return ms.ToArray();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Utf8.GetBytes(ErrorText(e));
        }
    }

    private static void AddBytes(ZipArchive zip, string entryName, byte[] bytes)
    {
        var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        using var s = entry.Open();
        s.Write(bytes);
    }

    private static string Guard(Func<string> part)
    {
        try
        {
            return part() ?? "error: null";
        }
        catch (Exception e)
        {
            return $"error: {e.GetType().Name}";
        }
    }

    /// <summary>
    /// Bounded by <see cref="DnsTimeout"/> twice over: the part's token is cancelled, and the wait itself ends even when the part
    /// ignores its token (the system resolver does not always honour cancellation).
    /// </summary>
    private async Task<string> GuardAsync(Func<CancellationToken, Task<string>> part, CancellationToken ct)
    {
        using var bound = new CancellationTokenSource(DnsTimeout, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, bound.Token);
        try
        {
            return await part(linked.Token).WaitAsync(DnsTimeout, time, ct).ConfigureAwait(false) ?? "error: null";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e) when (e is TimeoutException or OperationCanceledException)
        {
            return "error: timeout";
        }
        catch (Exception e)
        {
            return $"error: {e.GetType().Name}";
        }
    }

    private static string ErrorText(Exception e) => $"error: {e.GetType().Name}: {e.Message}";

    private void Prune()
    {
        string[] zips;
        try
        {
            zips = Directory.GetFiles(paths.DiagnosticsDir, "Tunnel-diagnostics-*.zip");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return;
        }

        // The timestamp in the name sorts chronologically.
        var old = zips.Where(z => ZipName().IsMatch(Path.GetFileName(z)))
            .OrderByDescending(z => Path.GetFileName(z), StringComparer.Ordinal)
            .Skip(KeepZips);
        foreach (var z in old)
            TryDelete(z);
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Best effort; pruned again at the next build.
        }
    }
}
