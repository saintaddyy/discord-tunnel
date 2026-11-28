using System.IO.Compression;

namespace Tunnel.Core.Updates;

/// <summary>
/// Extracts a downloaded release zip without trusting its entry names or sizes. Every entry is validated before anything is
/// written; the data goes to <c>targetDir + ".partial"</c>, which is renamed to <c>targetDir</c> only at the end and deleted on
/// any failure.
/// </summary>
public static class SafeZipExtractor
{
    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    public static void Extract(string zipPath, string targetDir, long maxTotalBytes = 300_000_000, int maxEntries = 5000)
    {
        targetDir = Path.GetFullPath(targetDir);
        if (Directory.Exists(targetDir) || File.Exists(targetDir))
            throw new InvalidDataException($"Target already exists: {targetDir}");

        var partial = targetDir + ".partial";
        try
        {
            if (Directory.Exists(partial))
                Directory.Delete(partial, recursive: true);

            using var zip = ZipFile.OpenRead(zipPath);
            var plan = Plan(zip, maxTotalBytes, maxEntries);

            Directory.CreateDirectory(partial);
            var root = partial + Path.DirectorySeparatorChar;
            long written = 0;
            foreach (var (entry, segments) in plan)
            {
                var dest = Path.GetFullPath(Path.Combine(partial, Path.Combine(segments)));
                if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Entry escapes the target folder: {entry.FullName}");

                if (IsDirectoryEntry(entry))
                {
                    Directory.CreateDirectory(dest);
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                using var input = entry.Open();
                using var output = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                var buffer = new byte[81920];
                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    written += read;
                    if (written > maxTotalBytes)
                        throw new InvalidDataException("Extracted size exceeds the limit");
                    output.Write(buffer, 0, read);
                }
            }

            Directory.Move(partial, targetDir);
        }
        catch
        {
            TryDelete(partial);
            throw;
        }
    }

    private static List<(ZipArchiveEntry Entry, string[] Segments)> Plan(ZipArchive zip, long maxTotalBytes, int maxEntries)
    {
        if (zip.Entries.Count > maxEntries)
            throw new InvalidDataException($"Too many entries: {zip.Entries.Count} > {maxEntries}");

        long declared = 0;
        var items = new List<(ZipArchiveEntry Entry, string[] Segments)>();
        foreach (var entry in zip.Entries)
        {
            declared += entry.Length;
            if (entry.Length < 0 || declared > maxTotalBytes)
                throw new InvalidDataException("Declared uncompressed size exceeds the limit");
            items.Add((entry, Validate(entry.FullName)));
        }

        // Strip one top-level folder shared by every entry (a file directly at the root prevents it).
        var top = items.Count > 0 ? items[0].Segments[0] : null;
        var strip = top is not null && items.All(i =>
            string.Equals(i.Segments[0], top, StringComparison.Ordinal) && (i.Segments.Length > 1 || IsDirectoryEntry(i.Entry)));

        var result = new List<(ZipArchiveEntry, string[])>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (entry, segments) in items)
        {
            var s = strip ? segments[1..] : segments;
            if (s.Length == 0)
                continue;
            var key = string.Join('/', s);
            if (!IsDirectoryEntry(entry) && !seen.Add(key))
                throw new InvalidDataException($"Duplicate entry: {entry.FullName}");
            result.Add((entry, s));
        }
        return result;
    }

    /// <summary>Returns the path segments of a safe relative entry name, or throws <see cref="InvalidDataException"/>.</summary>
    internal static string[] Validate(string fullName)
    {
        var name = fullName.Replace('\\', '/');
        if (name.Length == 0 || name[0] == '/' || name.Contains(':'))
            throw new InvalidDataException($"Rooted or drive-qualified entry: {fullName}");

        if (name.EndsWith('/'))
            name = name[..^1];
        var segments = name.Split('/');
        foreach (var seg in segments)
        {
            if (seg.Length == 0 || seg is "." or "..")
                throw new InvalidDataException($"Bad path segment in entry: {fullName}");
            if (seg.EndsWith('.') || seg.EndsWith(' '))
                throw new InvalidDataException($"Segment ends with a dot or space: {fullName}");
            if (seg.Any(c => c < 32 || c is '<' or '>' or '"' or '|' or '?' or '*'))
                throw new InvalidDataException($"Invalid character in entry: {fullName}");
            var stem = seg.Split('.')[0].TrimEnd(' ');
            if (ReservedNames.Contains(stem))
                throw new InvalidDataException($"Reserved device name in entry: {fullName}");
        }
        return segments;
    }

    private static bool IsDirectoryEntry(ZipArchiveEntry e) => e.FullName.EndsWith('/') || e.FullName.EndsWith('\\');

    private static void TryDelete(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
