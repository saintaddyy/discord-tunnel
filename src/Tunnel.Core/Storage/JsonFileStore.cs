using System.Text.Json;
using Tunnel.Contracts;

namespace Tunnel.Core.Storage;

/// <summary>
/// One JSON document on disk (config.json, state.json), serialized with <see cref="TunnelJson.Options"/>.
/// Load: missing file returns <c>defaults</c>; JSON that does not fit <typeparamref name="T"/> under the strict
/// <see cref="TunnelJson.Options"/> rules (syntax error, JSON <c>null</c>, missing or null non-nullable member) renames the file to
/// <c>&lt;name&gt;.corrupt-yyyyMMddHHmmss</c> (best effort) and returns <c>defaults</c>. Other I/O errors (access denied) propagate.
/// Save: writes <c>&lt;path&gt;.tmp</c>, flushes it to disk, then replaces <c>path</c> in one move. Windows refuses the replace while
/// any other handle is open on <c>path</c> (whatever its sharing mode: antivirus scan, the diagnostics builder copying it), so the
/// move is retried for about a second before the error propagates. Other readers of these files must hold them only briefly.
/// </summary>
public sealed class JsonFileStore<T>(string path, T defaults) where T : class
{
    private const int MoveAttempts = 10;   // 20 + 40 + ... + 180 ms = 0.9 s in the worst case

    private readonly Lock gate = new();

    public string Path { get; } = path;

    public T Load()
    {
        lock (gate)
        {
            if (!File.Exists(Path))
                return defaults;

            T? value;
            try
            {
                using var s = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                value = JsonSerializer.Deserialize<T>(s, TunnelJson.Options);
            }
            catch (JsonException)
            {
                value = null;
            }
            catch (FileNotFoundException)
            {
                return defaults;   // removed between the Exists check and the open
            }

            if (value is not null)
                return value;

            KeepCorruptCopy();
            return defaults;
        }
    }

    public void Save(T value)
    {
        ArgumentNullException.ThrowIfNull(value);
        lock (gate)
        {
            var dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path));
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var tmp = Path + ".tmp";
            using (var s = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(s, value, TunnelJson.Options);
                s.Flush(flushToDisk: true);
            }
            ReplaceWithRetry(tmp, Path);
        }
    }

    private static void ReplaceWithRetry(string tmp, string path)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(tmp, path, overwrite: true);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < MoveAttempts)
            {
                Thread.Sleep(20 * attempt);
            }
        }
    }

    private void KeepCorruptCopy()
    {
        var stamp = DateTimeOffset.Now.ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture);
        var target = $"{Path}.corrupt-{stamp}";
        for (var i = 1; File.Exists(target); i++)
            target = $"{Path}.corrupt-{stamp}-{i}";
        try
        {
            File.Move(Path, target);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Best effort: the unreadable file stays where it is and the next Save replaces it.
        }
    }
}
