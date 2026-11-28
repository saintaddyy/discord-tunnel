using System.Diagnostics;

namespace Tunnel.Platform.Zapret;

public sealed class ProcessQuery : IProcessQuery
{
    public IReadOnlyList<ProcessEntry> ByName(string imageName)
    {
        var bare = imageName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? imageName[..^4] : imageName;
        var result = new List<ProcessEntry>();
        foreach (var p in Process.GetProcessesByName(bare))
        {
            using (p)
            {
                result.Add(new ProcessEntry(p.Id, imageName, NativeMethods.TryGetImagePath(p.Id)));
            }
        }
        result.Sort((a, b) => a.Pid.CompareTo(b.Pid));
        return result;
    }

    public void Kill(int pid)
    {
        using var p = Process.GetProcessById(pid);
        p.Kill(entireProcessTree: true);
        p.WaitForExit(5000);
    }
}
