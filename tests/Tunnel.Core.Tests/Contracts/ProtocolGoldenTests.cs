using System.Text.Json;
using Tunnel.Contracts;
using Tunnel.Contracts.Protocol;

namespace Tunnel.Core.Tests.Contracts;

public class ProtocolGoldenTests
{
    public static IEnumerable<object[]> Examples() => Directory.GetFiles("examples", "*.json").Select(f => new object[] { f });

    [Theory, MemberData(nameof(Examples))]
    public void Golden_RoundTripsByteIdentical(string file)
    {
        var json = File.ReadAllText(file).Trim();
        object msg = Path.GetFileName(file) switch
        {
            var n when n.StartsWith("req-") => JsonSerializer.Deserialize<PipeRequest>(json, TunnelJson.Options)!,
            var n when n.StartsWith("reply-") => JsonSerializer.Deserialize<PipeReply>(json, TunnelJson.Options)!,
            _ => JsonSerializer.Deserialize<PipeEvent>(json, TunnelJson.Options)!,
        };
        Assert.Equal(json, JsonSerializer.Serialize(msg, msg.GetType(), TunnelJson.Options));
    }

    [Fact]
    public void EventStatus_DeserializesToStatusDto()
    {
        var ev = JsonSerializer.Deserialize<PipeEvent>(File.ReadAllText("examples/event-status.json"), TunnelJson.Options)!;
        var s = ev.Data.Deserialize<StatusDto>(TunnelJson.Options)!;
        Assert.Equal("zapret", s.Mode);
    }

    [Fact]
    public void EveryCommandHasAnExample() =>
        Assert.All(Commands.All, c => Assert.True(File.Exists($"examples/req-{c}.json") || Directory.GetFiles("examples", $"req-{c}-*.json").Length > 0, c));

    [Fact]
    public void ProbeTargets_LoadFromEmbeddedJson()
    {
        Assert.Equal(5, ProbeTargets.Discord.Count);
        Assert.Equal(2, ProbeTargets.Control.Count);
        Assert.Contains(ProbeTargets.Discord, t => t.MinBytes > 20 * 1024);
    }

    // --- additions beyond the plan's four tests ---

    [Fact]
    public void Commands_AreTheFixedTwelve() =>
        Assert.Equal(12, Commands.All.Count);

    [Fact]
    public void AppAllowed_IsStatusToggleDiagnostics()   // owner decision 1: unelevated Tunnel window
    {
        Assert.Equal(new[] { "buildDiagnostics", "getStatus", "setEnabled" }, Commands.AppAllowed.Order(StringComparer.Ordinal));
        Assert.Subset(Commands.All.ToHashSet(), Commands.AppAllowed.ToHashSet());
    }

    [Fact]
    public void DiscordOnly_AreHelloAndReports() =>
        Assert.Equal(new[] { "hello", "reportProbeResult", "reportVoice" }, Commands.DiscordOnly.Order(StringComparer.Ordinal));

    [Fact]
    public void EveryArgsRecord_DeserializesFromItsGoldenRequest()
    {
        T Args<T>(string file) =>
            JsonSerializer.Deserialize<PipeRequest>(File.ReadAllText($"examples/{file}"), TunnelJson.Options)!.Args!.Value.Deserialize<T>(TunnelJson.Options)!;

        Assert.Equal(DiscordVariant.Stable, Args<HelloArgs>("req-hello.json").Variant);
        Assert.False(Args<SetEnabledArgs>("req-setEnabled.json").Enabled);
        Assert.Equal("general (ALT3)", Args<SelectStrategyArgs>("req-selectStrategy.json").StrategyId);
        Assert.True(Args<StartProbeArgs>("req-startProbe.json").ConfirmDuringCall);
        var set = Args<SetSettingArgs>("req-setSetting-updateMode.json");
        Assert.Equal(UpdateMode.Auto, set.Value.Deserialize<UpdateMode>(TunnelJson.Options));
        Assert.Equal("service:GoodbyeDPI", Args<StopConflictArgs>("req-stopConflict.json").ConflictId);
        Assert.Equal(VoiceState.Connected, Args<VoiceReportArgs>("req-reportVoice.json").State);
        Assert.Equal(5, Args<ProbeResultArgs>("req-reportProbeResult.json").Checks.Count);
    }

    [Fact]
    public void EventProbeRequest_DeserializesToDto()
    {
        var ev = JsonSerializer.Deserialize<PipeEvent>(File.ReadAllText("examples/event-probeRequest.json"), TunnelJson.Options)!;
        Assert.Equal(Events.ProbeRequest, ev.Event);
        Assert.False(ev.Data.Deserialize<ProbeRequestDto>(TunnelJson.Options)!.ReuseSession);
    }

    [Fact]
    public void ReplyDiagnostics_DeserializesToResult()
    {
        var r = JsonSerializer.Deserialize<PipeReply>(File.ReadAllText("examples/reply-ok-diagnostics.json"), TunnelJson.Options)!;
        var zip = r.Result!.Value.Deserialize<DiagnosticsResult>(TunnelJson.Options)!.ZipPath;
        // The name M9 writes (Tunnel-diagnostics-yyyyMMddTHHmmss.zip, UTC) in the folder the mod bridge (M6) and Tunnel.exe (M11) accept.
        Assert.Matches(@"^Tunnel-diagnostics-\d{8}T\d{6}\.zip$", Path.GetFileName(zip));
        Assert.Equal(new TunnelPaths(@"C:\ProgramData\Tunnel").DiagnosticsDir, Path.GetDirectoryName(zip));
    }

    [Fact]
    public void GoldenHello_CarriesTheCurrentModVersion()   // mod/src/shared/protocol.js MOD_VERSION is checked against the same file
    {
        var req = JsonSerializer.Deserialize<PipeRequest>(File.ReadAllText("examples/req-hello.json"), TunnelJson.Options)!;
        Assert.Equal(TunnelConstants.ModVersion, req.Args!.Value.Deserialize<HelloArgs>(TunnelJson.Options)!.ModVersion);
    }

    [Theory, InlineData("examples/event-status.json"), InlineData("examples/reply-ok-status.json"),
     InlineData("examples/reply-ok-status-updateNotConfigured.json")]
    public void StatusPayload_RoundTripsAsStatusDto(string file)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(file));
        var payload = doc.RootElement.TryGetProperty("data", out var d) ? d : doc.RootElement.GetProperty("result");
        var dto = payload.Deserialize<StatusDto>(TunnelJson.Options)!;
        Assert.Equal(payload.GetRawText(), JsonSerializer.Serialize(dto, TunnelJson.Options));
    }

    // mod/src/shared/protocol.js UPDATE_STATES lists the same strings in the same order (mod/test/protocol.test.js).
    [Fact]
    public void UpdateStates_AreTheEightTheModKnows() =>
        Assert.Equal(
            ["idle", "available", "downloading", "installing", "needsNewerTunnel", "notApproved", "failed", "notConfigured"],
            Enum.GetValues<UpdateState>().Select(s => JsonSerializer.Serialize(s, TunnelJson.Options).Trim('"')));

    [Fact]
    public void GoldenNotConfigured_IsAStatusWithoutAnAvailableVersion()
    {
        var r = JsonSerializer.Deserialize<PipeReply>(File.ReadAllText("examples/reply-ok-status-updateNotConfigured.json"), TunnelJson.Options)!;
        Assert.Equal(new UpdateInfo(UpdateState.NotConfigured, null), r.Result!.Value.Deserialize<StatusDto>(TunnelJson.Options)!.Update);
    }

    [Fact]
    public void EventStatus_UsesEveryStatusDtoField()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText("examples/event-status.json"));
        var names = doc.RootElement.GetProperty("data").EnumerateObject().Select(p => p.Name).ToHashSet();
        Assert.All(typeof(StatusDto).GetProperties(), p =>
            Assert.Contains(JsonNamingPolicy.CamelCase.ConvertName(p.Name), names));
    }

    [Fact]
    public void EnumIntegers_AreRefused() =>
        Assert.Throws<JsonException>(() =>
            JsonSerializer.Deserialize<VoiceReportArgs>("{\"state\":3,\"inCall\":true,\"source\":\"dom\"}", TunnelJson.Options));

    [Fact]
    public void ProbeTargets_GatewayHasModUrl_OthersDoNot()
    {
        Assert.Single(ProbeTargets.All, t => t.Kind == ProbeKind.WebSocketHello);
        Assert.All(ProbeTargets.All, t => Assert.Equal(t.Kind == ProbeKind.WebSocketHello, t.ModUrl is not null));
    }
}
