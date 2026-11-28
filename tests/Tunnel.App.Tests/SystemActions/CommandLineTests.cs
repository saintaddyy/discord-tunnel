using System.IO;
using Tunnel.App.SystemActions;
using Tunnel.Contracts.Protocol;
using Tunnel.Platform.Users;

namespace Tunnel.App.Tests.SystemActions;

public class CommandLineTests
{
    private static readonly InteractiveUserInfo User =
        new("S-1-5-21-1", @"PC\anna", @"C:\Users\anna\AppData\Local", @"C:\Users\anna\Desktop", @"C:\Users\anna\AppData\Roaming");

    [Fact]
    public void DefenderArgs_EscapesQuote() =>
        Assert.Equal(["-NoProfile", "-NonInteractive", "-Command", "Add-MpPreference -ExclusionPath 'C:\\ProgramData\\Tunnel\\zapret'"],
            Defender.BuildArgs(true, @"C:\ProgramData\Tunnel\zapret"));

    [Fact]
    public void DefenderArgs_Remove() =>
        Assert.Equal("Remove-MpPreference -ExclusionPath 'C:\\ProgramData\\Tunnel\\zapret'", Defender.BuildArgs(false, @"C:\ProgramData\Tunnel\zapret")[3]);

    [Fact]
    public void DefenderArgs_PathWithQuote() => Assert.Contains("'C:\\a''b'", Defender.BuildArgs(true, @"C:\a'b")[3]);

    [Fact]
    public void ServiceBinaryPath_IsQuoted()
    {
        Assert.Equal("\"C:\\ProgramData\\Tunnel\\bin\\TunnelService.exe\"", ServiceInstaller.QuotedBinaryPath(@"C:\ProgramData\Tunnel\bin\TunnelService.exe"));
        Assert.Equal("\"C:\\a b\\TunnelService.exe\"", ServiceInstaller.QuotedBinaryPath("\"C:\\a b\\TunnelService.exe\""));
    }

    [Fact]
    public void ServiceFailureActions_RestartTwiceThenEveryMinute()
    {
        Assert.Equal(86400u, ServiceInstaller.ResetPeriodSeconds);
        Assert.Equal([(1, 5000u), (1, 5000u), (1, 60000u)], ServiceInstaller.RestartActions().Select(x => (x.Type, x.Delay)).ToArray());
    }

    [Fact]
    public void ScmStructs_MatchNativeLayout()
    {
        // win-x64: SC_ACTION = 2 DWORDs; SERVICE_FAILURE_ACTIONSW = DWORD(+pad), 2 pointers, DWORD(+pad), pointer.
        Assert.Equal(8, IntPtr.Size);
        Assert.Equal(8, System.Runtime.InteropServices.Marshal.SizeOf<ScmNative.ScAction>());
        Assert.Equal(40, System.Runtime.InteropServices.Marshal.SizeOf<ScmNative.ServiceFailureActions>());
        Assert.Equal(4, System.Runtime.InteropServices.Marshal.SizeOf<ScmNative.ServiceFailureActionsFlag>());
    }

    [Fact]
    public void ServiceExists_ReadOnlyQuery()
    {
        // Read-only SCM queries (SC_MANAGER_CONNECT + SERVICE_QUERY_STATUS); nothing is created or changed.
        Assert.False(ServiceInstaller.Exists("Tunnel-test-" + Guid.NewGuid().ToString("N")));
        Assert.True(ServiceInstaller.Exists("RpcSs"));
    }

    [Fact]
    public void ServiceDisplayName_IsNotTakenByAnotherServiceOrDriver()
    {
        // CreateService answers ERROR_DUPLICATE_SERVICE_NAME (1078) when the display name is the key name or the display name
        // of any other entry of the SCM database, drivers included. Windows ships a driver whose key name is "tunnel"
        // (tunnel.sys), so a service can never be shown as plain "Tunnel". Read-only enumeration; nothing is changed.
        var name = Tunnel.Contracts.TunnelConstants.ServiceDisplayName;
        Assert.NotEqual("Tunnel", name, StringComparer.OrdinalIgnoreCase);

        var all = System.ServiceProcess.ServiceController.GetServices().Concat(System.ServiceProcess.ServiceController.GetDevices()).ToList();
        try
        {
            var taken = all
                .Where(s => !Same(s.ServiceName, Tunnel.Contracts.TunnelConstants.ServiceName))   // our own service, once installed
                .Where(s => Same(s.ServiceName, name) || Same(s.DisplayName, name))
                .Select(s => s.ServiceName)
                .ToList();
            Assert.Empty(taken);
        }
        finally
        {
            foreach (var s in all)
                s.Dispose();
        }

        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(DiscordVariant.Stable, "Discord.lnk")]
    [InlineData(DiscordVariant.Ptb, "Discord PTB.lnk")]
    [InlineData(DiscordVariant.Canary, "Discord Canary.lnk")]
    public void LauncherShortcutPath_PerVariant(DiscordVariant v, string name) =>
        Assert.Equal(Path.Combine(@"C:\Users\anna\AppData\Roaming", "Microsoft", "Windows", "Start Menu", "Programs", "Discord Inc", name),
            DiscordLauncher.ShortcutPath(User, v));

    [Fact]
    public void LaunchPlan_SameUser_UsesExplorer()
    {
        var p = DiscordLauncher.Plan("S-1-5-21-1", User, DiscordVariant.Stable);
        Assert.Equal(LaunchKind.ShellAsSameUser, p.Kind);
        Assert.Equal(DiscordLauncher.ExplorerExe, p.FileName);
        Assert.Equal([DiscordLauncher.ShortcutPath(User, DiscordVariant.Stable)], p.Arguments);
    }

    [Fact]
    public void LaunchPlan_DifferentAdmin_UsesUserToken()
    {
        var p = DiscordLauncher.Plan("S-1-5-21-9", User, DiscordVariant.Canary);
        Assert.Equal(LaunchKind.UserToken, p.Kind);
        Assert.Equal(@"C:\Users\anna\AppData\Local\DiscordCanary\Update.exe", p.FileName);
        Assert.Equal(["--processStart", "DiscordCanary.exe"], p.Arguments);
        Assert.Equal(@"C:\Users\anna\AppData\Local\DiscordCanary", p.WorkingDirectory);
    }

    [Fact]
    public void LaunchPlan_SidComparisonIgnoresCase() =>
        Assert.Equal(LaunchKind.ShellAsSameUser, DiscordLauncher.Plan("s-1-5-21-1", User, DiscordVariant.Stable).Kind);

    [Fact]
    public void Tools_AreAbsolutePaths()
    {
        var windows = Path.GetDirectoryName(Environment.SystemDirectory)!;
        foreach (var exe in new[] { Defender.Exe, DiscordLauncher.ExplorerExe })
        {
            Assert.True(Path.IsPathFullyQualified(exe), exe);
            Assert.StartsWith(windows, exe, StringComparison.OrdinalIgnoreCase);
        }
        Assert.EndsWith(@"WindowsPowerShell\v1.0\powershell.exe", Defender.Exe, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EmbeddedPayload_MissingResource_ThrowsClearError()
    {
        // The payload is embedded by M12; until then the resources do not exist and the installer must say so.
        var p = new EmbeddedPayload(typeof(CommandLineTests).Assembly);
        var e = Assert.Throws<InvalidOperationException>(() => p.ServiceExe());
        Assert.Contains("payload/TunnelService.exe", e.Message);
    }
}
