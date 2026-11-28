using System.ComponentModel;
using System.IO;
using Tunnel.App.Install;

namespace Tunnel.App.Tests.Install;

public class InstallLogTests
{
    [Fact]
    public void Describe_IncludesInnerExceptions_OnOneLine()
    {
        var e = new InvalidOperationException("Cannot start service TunnelService on computer '.'.",
            new Win32Exception(1053, "The service did not respond\r\nin time."));
        Assert.Equal("InvalidOperationException: Cannot start service TunnelService on computer '.'. ---> Win32Exception: The service did not respond in time.",
            InstallLog.Describe(e));
    }

    [Fact]
    public void FormatLine_TimestampStepCodeDetail()
    {
        var now = new DateTimeOffset(2026, 11, 27, 14, 5, 9, 123, TimeSpan.FromHours(3));
        Assert.Equal("2026-11-27T14:05:09.123+03:00 RegisterService service Win32Exception: x",
            InstallLog.FormatLine(now, "RegisterService", "service", "Win32Exception: x"));
        Assert.EndsWith(" CopyFiles copyFailed -", InstallLog.FormatLine(now, "CopyFiles", "copyFailed", null), StringComparison.Ordinal);
    }

    [Fact]
    public void Append_CreatesFolder_AndAppends()
    {
        var dir = Path.Combine(Directory.CreateTempSubdirectory("tunnel-log-").FullName, "logs");
        try
        {
            InstallLog.Append(dir, "one");
            InstallLog.Append(dir, "two");
            Assert.Equal(["one", "two"], File.ReadAllLines(Path.Combine(dir, InstallLog.FileName)));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(dir)!, recursive: true);
        }
    }

    [Fact]
    public void Append_SwallowsIoErrors()
    {
        var root = Directory.CreateTempSubdirectory("tunnel-log-").FullName;
        try
        {
            var file = Path.Combine(root, "logs");
            File.WriteAllText(file, "a file where the folder should be");
            InstallLog.Append(file, "line");   // no throw
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Append_NeverThroughAJunction()
    {
        var root = Directory.CreateTempSubdirectory("tunnel-log-").FullName;
        try
        {
            var elsewhere = Directory.CreateDirectory(Path.Combine(root, "elsewhere")).FullName;
            var logs = Path.Combine(root, "logs");
            InstallerTests.CreateJunction(logs, elsewhere);

            InstallLog.Append(logs, "line");

            Assert.Empty(Directory.GetFileSystemEntries(elsewhere));
            Directory.Delete(logs);   // the link itself, before the recursive delete below
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
