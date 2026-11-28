using System.Reflection;
using Tunnel.Contracts.Protocol;

namespace Tunnel.Core.Tests.Contracts;

/// <summary>
/// The authorization table of the control pipe (spec 7.2, owner decision 1). The expected values are written out here on purpose,
/// not derived from Commands.AppAllowed / DiscordOnly: a change to those sets must fail a test.
/// </summary>
public class ClientAuthorizationTests
{
    private static readonly string[] Twelve =
    [
        "hello", "getStatus", "setEnabled", "selectStrategy", "startProbe", "setSetting", "checkUpdate",
        "installUpdate", "buildDiagnostics", "stopConflict", "reportVoice", "reportProbeResult",
    ];

    private static readonly string[] AppMay = ["getStatus", "setEnabled", "buildDiagnostics"];
    private static readonly string[] OnlyDiscordMay = ["hello", "reportVoice", "reportProbeResult"];

    public static IEnumerable<object[]> Matrix() =>
        from kind in Enum.GetValues<ClientKind>()
        from cmd in Twelve
        select new object[] { kind, cmd };

    [Theory, MemberData(nameof(Matrix))]
    public void IsAllowed_FollowsTheFixedTable(ClientKind kind, string cmd)
    {
        var expected = kind switch
        {
            ClientKind.Discord => true,
            ClientKind.Installer => !OnlyDiscordMay.Contains(cmd),
            ClientKind.App => AppMay.Contains(cmd),
            _ => throw new InvalidOperationException($"New ClientKind {kind}: decide its commands and extend this test"),
        };
        Assert.Equal(expected, Commands.IsAllowed(kind, cmd));
    }

    [Fact]
    public void Commands_AreExactlyTheTwelve() =>
        Assert.Equal(Twelve.Order(StringComparer.Ordinal), Commands.All.Order(StringComparer.Ordinal));

    [Fact]
    public void ClientKinds_AreExactlyThree() =>
        Assert.Equal(["Installer", "Discord", "App"], Enum.GetNames<ClientKind>());

    [Theory]
    [InlineData("selectStrategy"), InlineData("startProbe"), InlineData("setSetting"), InlineData("checkUpdate")]
    [InlineData("installUpdate"), InlineData("stopConflict"), InlineData("hello"), InlineData("reportVoice"), InlineData("reportProbeResult")]
    public void App_UnelevatedTunnelWindow_IsRefused(string cmd) =>
        Assert.False(Commands.IsAllowed(ClientKind.App, cmd));

    [Theory]
    [InlineData("runShell"), InlineData(""), InlineData("GetStatus"), InlineData("getstatus"), InlineData(" getStatus"), InlineData("getStatus ")]
    [InlineData("getStatus\0"), InlineData("status"), InlineData("probeRequest"), InlineData(null)]
    public void UnknownCommand_IsRefusedForEveryKind(string? cmd) =>
        Assert.All(Enum.GetValues<ClientKind>(), kind => Assert.False(Commands.IsAllowed(kind, cmd!)));

    [Theory, InlineData(-1), InlineData(3), InlineData(99)]
    public void UndefinedClientKind_IsRefusedForEveryCommand(int kind) =>
        Assert.All(Twelve, cmd => Assert.False(Commands.IsAllowed((ClientKind)kind, cmd)));

    [Fact]
    public void EveryCommandConstant_IsInAll() =>
        Assert.Equal(Commands.All.Order(StringComparer.Ordinal), Constants(typeof(Commands)).Order(StringComparer.Ordinal));

    [Fact]
    public void ErrorCodes_AreTheFixedEleven()   // same list as mod/test/protocol.test.js "error codes mirror C#"
    {
        string[] expected = ["badRequest", "busy", "callActive", "conflict", "discordNotRunning", "internal", "notAllowed", "notAvailable",
            "rateLimited", "unknownCommand", "unknownStrategy"];
        Assert.Equal(expected, ErrorCodes.All.Order(StringComparer.Ordinal));
        Assert.Equal(expected, Constants(typeof(ErrorCodes)).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Events_AreStatusAndProbeRequest() =>
        Assert.Equal(["probeRequest", "status"], Constants(typeof(Events)).Order(StringComparer.Ordinal));

    private static IEnumerable<string> Constants(Type t) =>
        t.GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!);
}
