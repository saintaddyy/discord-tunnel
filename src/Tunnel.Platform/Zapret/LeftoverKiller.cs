using System.ComponentModel;
using System.Diagnostics;

namespace Tunnel.Platform.Zapret;

/// <summary>On service start: kills winws left over from Tunnel's own zapret folder (spec 7.1 process hygiene).</summary>
public static class LeftoverKiller
{
    /// <summary>
    /// Kills every <c>winws.exe</c> / <c>winws2.exe</c> whose image path (QueryFullProcessImageName) is under
    /// <paramref name="zapretDir"/>. Processes outside it, or whose path cannot be read, are never touched.
    /// </summary>
    public static int KillUnder(string zapretDir)
    {
        var killed = 0;
        foreach (var name in new[] { "winws", "winws2" })
        {
            foreach (var p in Process.GetProcessesByName(name))
            {
                using (p)
                {
                    var image = NativeMethods.TryGetImagePath(p.Id);
                    if (image is null || !WinwsRunner.IsUnder(image, zapretDir)) continue;
                    try
                    {
                        p.Kill(entireProcessTree: true);
                        p.WaitForExit(3000);
                        killed++;
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
                    {
                        // exited meanwhile, or not killable
                    }
                }
            }
        }
        return killed;
    }
}
