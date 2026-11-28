using System.IO;

namespace Tunnel.App.Install;

/// <summary>
/// Deletes folder trees without ever following a junction or symlink: a reparse point is removed as a link and its target is
/// untouched (same rule as <c>UpdateManager.DeleteTree</c>).
/// </summary>
public static class TreeCleaner
{
    /// <summary>Deletes everything inside <paramref name="dir"/>; the folder itself stays.</summary>
    /// <param name="onLocked">Called for a file or folder that cannot be deleted now; null → the exception propagates.</param>
    /// <param name="takeControl">
    /// Called once for a real subfolder that refuses to be listed or emptied (planted with an ACL that denies administrators);
    /// it must make the folder ours (owner + ACL), then the folder is tried again.
    /// </param>
    public static void DeleteContents(string dir, Action<string>? onLocked = null, Action<string>? takeControl = null)
    {
        foreach (var child in new DirectoryInfo(dir).EnumerateFileSystemInfos())
            DeleteEntry(child, onLocked, takeControl);
    }

    /// <summary>Deletes <paramref name="dir"/> and its content (a link itself is removed as a link). Missing → nothing.</summary>
    public static void DeleteTree(string dir, Action<string>? onLocked = null)
    {
        var info = new DirectoryInfo(dir);
        if (!info.Exists)
        {
            if (File.Exists(dir))
                DeleteEntry(new FileInfo(dir), onLocked, null);
            return;
        }
        DeleteEntry(info, onLocked, null);
    }

    private static void DeleteEntry(FileSystemInfo entry, Action<string>? onLocked, Action<string>? takeControl)
    {
        if (entry is DirectoryInfo sub && !sub.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            try
            {
                EmptyFolder(sub, onLocked, takeControl);
            }
            catch (UnauthorizedAccessException) when (takeControl is not null)
            {
                takeControl(sub.FullName);
                EmptyFolder(sub, onLocked, takeControl);
            }
        }
        try
        {
            if (entry.Attributes.HasFlag(FileAttributes.ReadOnly))
                entry.Attributes &= ~FileAttributes.ReadOnly;
            entry.Delete();   // a reparse-point directory is removed as a link (DirectoryInfo.Delete without recursion)
        }
        catch (Exception e) when (onLocked is not null && e is IOException or UnauthorizedAccessException)
        {
            onLocked(entry.FullName);
        }
    }

    private static void EmptyFolder(DirectoryInfo dir, Action<string>? onLocked, Action<string>? takeControl)
    {
        foreach (var child in dir.EnumerateFileSystemInfos().ToList())
            DeleteEntry(child, onLocked, takeControl);
    }
}
