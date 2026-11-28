using System.Security.Principal;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Control;
using Tunnel.Platform.Pipes;

namespace Tunnel.Platform.Tests.Pipes;

public class ClientAuthorizerTests
{
    private static readonly bool Elevated = ProcessIdentity.IsElevatedAdmin(Environment.ProcessId);
    private static readonly string Me = WindowsIdentity.GetCurrent().User!.Value;
    private const int DeadPid = int.MaxValue - 3;

    private static void AssertRefused(ClientInfo? c)
    {
        if (Elevated)
            Assert.Equal(ClientKind.Installer, c!.Kind);
        else
            Assert.Null(c);
    }

    [Fact]
    public void ProcessIdentity_OwnProcess()
    {
        Assert.Equal(Environment.ProcessPath, ProcessIdentity.ImagePath(Environment.ProcessId), StringComparer.OrdinalIgnoreCase);
        Assert.Equal(Me, ProcessIdentity.UserSid(Environment.ProcessId)!.Value);
    }

    [Fact]
    public void ProcessIdentity_DeadPid_Null()
    {
        Assert.Null(ProcessIdentity.ImagePath(DeadPid));
        Assert.Null(ProcessIdentity.UserSid(DeadPid));
        Assert.False(ProcessIdentity.IsElevatedAdmin(DeadPid));
    }

    [Fact]
    public void Authorizer_TestHost_IsNotDiscord() =>
        AssertRefused(new ClientAuthorizer(() => [@"C:\Users\x\AppData\Local\Discord"], @"C:\nowhere\Tunnel.exe").Authorize("c1", Environment.ProcessId));

    [Fact]
    public void Authorizer_DiscordNameOutsideRoot_Refused()
    {
        using var p = new TestProcess("Discord.exe");
        AssertRefused(new ClientAuthorizer(() => [@"C:\nowhere\Discord"], @"C:\nowhere\Tunnel.exe").Authorize("c1", p.Process.Id));
    }

    [Fact]
    public void Authorizer_DiscordNameInSiblingFolderWithSamePrefix_Refused()
    {
        using var p = new TestProcess(@"DiscordEvil\app-1.0.1\Discord.exe");
        AssertRefused(new ClientAuthorizer(() => [Path.Combine(p.Root, "Discord")], @"C:\nowhere\Tunnel.exe").Authorize("c1", p.Process.Id));
    }

    [Theory, InlineData("Discord.exe"), InlineData("discordptb.EXE"), InlineData("DiscordCanary.exe")]
    public void Authorizer_DiscordNameInsideRoot_Accepted(string image)
    {
        using var p = new TestProcess(@"Discord\app-1.0.1\" + image);
        var root = Path.Combine(p.Root, "Discord").ToUpperInvariant() + @"\";
        var c = new ClientAuthorizer(() => [root], @"C:\nowhere\Tunnel.exe").Authorize("c1", p.Process.Id);
        Assert.NotNull(c);
        Assert.Equal(ClientKind.Discord, c.Kind);
        Assert.Equal("c1", c.ConnectionId);
        Assert.Equal(p.Process.Id, c.Pid);
        Assert.Equal(Me, c.Sid);
    }

    [Fact]
    public void Authorizer_OtherImageInsideRoot_Refused()
    {
        using var p = new TestProcess(@"Discord\app-1.0.1\Update.exe");
        AssertRefused(new ClientAuthorizer(() => [Path.Combine(p.Root, "Discord")], @"C:\nowhere\Tunnel.exe").Authorize("c1", p.Process.Id));
    }

    [Fact]
    public void Authorizer_AppExe_IsApp()
    {
        using var p = new TestProcess("Tunnel.exe");
        var c = new ClientAuthorizer(() => [], p.ExePath.ToUpperInvariant()).Authorize("c1", p.Process.Id);
        Assert.NotNull(c);
        Assert.Equal(Elevated ? ClientKind.Installer : ClientKind.App, c.Kind);
        Assert.Equal(Me, c.Sid);
    }

    [Fact]
    public void Authorizer_TunnelExeElsewhere_Refused()
    {
        using var p = new TestProcess(@"other\Tunnel.exe");
        AssertRefused(new ClientAuthorizer(() => [], Path.Combine(p.Root, "Tunnel.exe")).Authorize("c1", p.Process.Id));
    }

    [Fact]
    public void Authorizer_DeadPid_Refused() =>
        Assert.Null(new ClientAuthorizer(() => [@"C:\x\Discord"], @"C:\x\Tunnel.exe").Authorize("c1", DeadPid));

    [Fact]
    public void Authorizer_RootsThrow_TreatedAsNone()
    {
        using var p = new TestProcess(@"Discord\Discord.exe");
        AssertRefused(new ClientAuthorizer(() => throw new IOException("config unreadable"), @"C:\nowhere\Tunnel.exe").Authorize("c1", p.Process.Id));
    }

    [Fact]
    public void Authorizer_EmptyRoot_Ignored()
    {
        using var p = new TestProcess(@"Discord\Discord.exe");
        AssertRefused(new ClientAuthorizer(() => ["", "  "], @"C:\nowhere\Tunnel.exe").Authorize("c1", p.Process.Id));
    }
}
