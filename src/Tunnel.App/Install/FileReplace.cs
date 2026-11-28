using System.IO;

namespace Tunnel.App.Install;

/// <summary>Writes a file through <c>.tmp</c> + move; a target that is in use (the old Tunnel window) is renamed out of the way first.</summary>
public static class FileReplace
{
    public const string OldSuffix = ".old-";

    public static void Write(Stream source, string target)
    {
        var tmp = target + ".tmp";
        using (var output = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            source.CopyTo(output);
            output.Flush(flushToDisk: true);
        }
        try
        {
            File.Move(tmp, target, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A running exe cannot be overwritten but can be renamed.
            File.Move(target, target + OldSuffix + Guid.NewGuid().ToString("N"));
            File.Move(tmp, target);
        }
    }

    /// <summary>Best effort: removes renamed copies from earlier runs once nothing runs them any more.</summary>
    public static void CleanupOldCopies(string dir)
    {
        foreach (var f in Directory.EnumerateFiles(dir, "*" + OldSuffix + "*"))
        {
            try
            {
                File.Delete(f);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
