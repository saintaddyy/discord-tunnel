using System.IO;

namespace Tunnel.App.SystemActions;

/// <summary>
/// Copies the service's diagnostics zip (under <c>%ProgramData%\Tunnel\diagnostics</c>, readable by Users) to the current user's
/// own Desktop. The unelevated window runs as that user, so no impersonation is needed. A path from the pipe outside the
/// diagnostics folder is refused.
/// </summary>
public static class DiagnosticsCopier
{
    public static string CopyToDesktop(string zipPath, string diagnosticsDir, string desktopDir)
    {
        var full = Path.GetFullPath(zipPath);
        var root = Path.GetFullPath(diagnosticsDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !full.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The diagnostics archive is not in Tunnel's diagnostics folder.");
        if (File.GetAttributes(full).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("The diagnostics archive is a link.");

        Directory.CreateDirectory(desktopDir);
        var name = Path.GetFileNameWithoutExtension(full);
        var target = Path.Combine(desktopDir, name + ".zip");
        for (var i = 2; File.Exists(target); i++)
            target = Path.Combine(desktopDir, $"{name} ({i}).zip");
        File.Copy(full, target);
        return target;
    }
}
