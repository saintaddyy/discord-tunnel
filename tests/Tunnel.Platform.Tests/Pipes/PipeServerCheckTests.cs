using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using Tunnel.Platform.Pipes;
using static Tunnel.Platform.Tests.Pipes.PipeTestKit;

namespace Tunnel.Platform.Tests.Pipes;

/// <summary>
/// The client's "is this really the Tunnel service" check. The unelevated Tunnel window cannot read the image path of a
/// LocalSystem process, so it must not depend on it (owner decision 1).
/// </summary>
public class PipeServerCheckTests
{
    private const string Expected = @"C:\ProgramData\Tunnel\bin\TunnelService.exe";
    private static readonly SecurityIdentifier System = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier Admins = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier SomeUser = new("S-1-5-21-1-2-3-1001");

    [Fact]
    public void ReadableImage_MustMatch_OwnerAndSessionIgnored()
    {
        Assert.True(PipeServerCheck.Decide(Expected.ToUpperInvariant(), Expected, null, null));
        Assert.False(PipeServerCheck.Decide(@"C:\Users\x\evil.exe", Expected, 0, System));
    }

    [Fact]
    public void UnreadableImage_Session0AndSystemOrAdminsOwner_Accepted()
    {
        Assert.True(PipeServerCheck.Decide(null, Expected, 0, System));
        Assert.True(PipeServerCheck.Decide(null, Expected, 0, Admins));
    }

    [Fact]
    public void UnreadableImage_UserOwnedPipe_Rejected() => Assert.False(PipeServerCheck.Decide(null, Expected, 0, SomeUser));

    [Fact]
    public void UnreadableImage_NotSession0_Rejected() => Assert.False(PipeServerCheck.Decide(null, Expected, 1, System));

    [Fact]
    public void UnreadableImage_NothingReadable_Rejected()
    {
        Assert.False(PipeServerCheck.Decide(null, Expected, null, System));
        Assert.False(PipeServerCheck.Decide(null, Expected, 0, null));
    }

    [Theory]
    [InlineData("S-1-5-19")]   // LocalService
    [InlineData("S-1-5-20")]   // NetworkService
    [InlineData("S-1-1-0")]
    public void UnreadableImage_OtherServiceAccounts_Rejected(string owner) =>
        Assert.False(PipeServerCheck.Decide(null, Expected, 0, new SecurityIdentifier(owner)));

    /// <summary>The facts the fallback relies on are readable through a client handle opened the way the client opens it.</summary>
    [Fact]
    public async Task SessionAndOwner_ReadableFromClientHandle()
    {
        var name = NewPipeName();
        await using var server = NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous, 4096, 4096, PipeAcl.Create([WindowsIdentity.GetCurrent().User!]));
        var accept = server.WaitForConnectionAsync();
        await using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        await client.ConnectAsync(5000);
        await accept;

        using var me = Process.GetCurrentProcess();
        Assert.Equal((uint)me.SessionId, PipeServerCheck.ServerSessionId(client));
        Assert.Equal(WindowsIdentity.GetCurrent().Owner, PipeServerCheck.Owner(client));
        Assert.True(PipeServerCheck.IsExpectedServer(client, Environment.ProcessPath!));
        Assert.False(PipeServerCheck.IsExpectedServer(client, Expected));
    }

    /// <summary>
    /// The production ACL gives a registered user read/write only (no FullControl, unlike <see cref="PipeTestKit.TestAcl"/>): the
    /// way the mod (libuv) and the C# client open the pipe — GENERIC_READ | GENERIC_WRITE — must still connect and work both ways.
    /// </summary>
    [Fact]
    public async Task ProductionAcl_RegisteredUser_ConnectsReadWrite()
    {
        var name = NewPipeName();
        await using var server = NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous, 4096, 4096, PipeAcl.Create([WindowsIdentity.GetCurrent().User!]));
        var accept = server.WaitForConnectionAsync();
        await using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        await client.ConnectAsync(5000);
        await accept;

        await client.WriteAsync("ping\n"u8.ToArray());
        await client.FlushAsync();
        Assert.Equal("ping", await new NdjsonReader(server).ReadLineAsync(default));

        await server.WriteAsync("pong\n"u8.ToArray());
        await server.FlushAsync();
        Assert.Equal("pong", await new NdjsonReader(client).ReadLineAsync(default));
    }
}
