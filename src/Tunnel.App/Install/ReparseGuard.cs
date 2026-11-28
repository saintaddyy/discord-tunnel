using System.IO;

namespace Tunnel.App.Install;

/// <summary>
/// Used when the uninstaller must touch a profile with admin rights (the registered user is not logged on, so there is no token
/// to impersonate): it refuses any path that passes through a junction or symlink the user could have planted.
/// </summary>
public static class ReparseGuard
{
    /// <summary>True when no existing component from the drive root down to <paramref name="path"/> is a reparse point.</summary>
    public static bool PathIsClean(string path)
    {
        if (!Path.IsPathFullyQualified(path))
            return false;
        var full = Path.GetFullPath(path);
        for (var current = full; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
        {
            FileAttributes attributes;
            try
            {
                attributes = File.GetAttributes(current);
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
            {
                continue;   // a missing component cannot redirect anything
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return false;
            }
            if (IsReparse(attributes))
                return false;
        }
        return true;
    }

    internal static bool IsReparse(FileAttributes a) => (a & FileAttributes.ReparsePoint) != 0;
}
