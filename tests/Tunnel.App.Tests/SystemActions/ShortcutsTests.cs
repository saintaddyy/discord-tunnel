using System.IO;
using Tunnel.App.SystemActions;

namespace Tunnel.App.Tests.SystemActions;

/// <summary>The real shortcut writer, against a temp folder only (never the real all-users Start menu).</summary>
public class ShortcutsTests
{
    [Fact]
    public void CreateThenRemove_InTempFolder()
    {
        var dir = Directory.CreateTempSubdirectory("tunnel-lnk-").FullName;
        try
        {
            var s = new Shortcuts(dir);
            var target = Path.Combine(dir, "Tunnel.exe");
            File.WriteAllBytes(target, [0]);
            s.CreateAllUsers("Tunnel", target);
            Assert.True(File.Exists(s.PathFor("Tunnel")));
            Assert.True(new FileInfo(s.PathFor("Tunnel")).Length > 0);
            s.RemoveAllUsers("Tunnel");
            Assert.False(File.Exists(s.PathFor("Tunnel")));
            s.RemoveAllUsers("Tunnel");   // idempotent
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
