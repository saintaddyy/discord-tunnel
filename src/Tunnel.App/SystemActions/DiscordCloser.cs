using System.IO;
using System.ComponentModel;
using System.Diagnostics;
using Tunnel.Contracts.Protocol;

namespace Tunnel.App.SystemActions;

/// <summary>
/// Kills <c>Discord.exe</c> / <c>DiscordPTB.exe</c> / <c>DiscordCanary.exe</c> owned by one user. Closing the window is not
/// enough: Discord minimizes to the tray and keeps the files of its app folder open.
/// </summary>
public sealed class DiscordCloser : IDiscordCloser
{
    private static readonly (DiscordVariant Variant, string Image)[] Images =
        [(DiscordVariant.Stable, "Discord"), (DiscordVariant.Ptb, "DiscordPTB"), (DiscordVariant.Canary, "DiscordCanary")];

    public IReadOnlyCollection<DiscordVariant> RunningFor(string sid)
    {
        var result = new List<DiscordVariant>();
        foreach (var (variant, image) in Images)
        {
            if (ProcessesOf(image, sid).Count > 0)
                result.Add(variant);
        }
        return result;
    }

    public void CloseAll(string sid)
    {
        foreach (var (_, image) in Images)
        {
            foreach (var p in ProcessesOf(image, sid))
            {
                using (p)
                {
                    try
                    {
                        p.Kill(entireProcessTree: true);
                        p.WaitForExit(5000);
                    }
                    catch (Exception e) when (e is InvalidOperationException or Win32Exception)
                    {
                        // exited meanwhile
                    }
                }
            }
        }
    }

    private static List<Process> ProcessesOf(string image, string sid)
    {
        var mine = new List<Process>();
        foreach (var p in Process.GetProcessesByName(image))
        {
            if (string.Equals(NativeMethods.ProcessOwnerSid(p.Id), sid, StringComparison.OrdinalIgnoreCase))
                mine.Add(p);
            else
                p.Dispose();
        }
        return mine;
    }
}
