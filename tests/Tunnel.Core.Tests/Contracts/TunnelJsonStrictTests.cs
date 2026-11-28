using System.Text.Json;
using Tunnel.Contracts;
using Tunnel.Contracts.Config;
using Tunnel.Contracts.Protocol;

namespace Tunnel.Core.Tests.Contracts;

/// <summary>TunnelJson.Options is strict on read: a non-nullable C# member is present and non-null after deserialization.</summary>
public class TunnelJsonStrictTests
{
    private static T? Read<T>(string json) => JsonSerializer.Deserialize<T>(json, TunnelJson.Options);

    private static T Args<T>(string requestJson) => Read<PipeRequest>(requestJson)!.Args!.Value.Deserialize<T>(TunnelJson.Options)!;

    [Theory]
    [InlineData("{}")]                                      // would silently mean "turn bypass off"
    [InlineData("{\"enabled\":null}")]
    [InlineData("{\"enabled\":\"true\"}")]
    [InlineData("{\"enabled\":1}")]
    public void SetEnabledArgs_NeedsARealBool(string json) =>
        Assert.Throws<JsonException>(() => Read<SetEnabledArgs>(json));

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"strategyId\":null}")]
    [InlineData("{\"strategyId\":5}")]
    public void SelectStrategyArgs_NeedsAString(string json) =>
        Assert.Throws<JsonException>(() => Read<SelectStrategyArgs>(json));

    [Theory]
    [InlineData("{\"id\":1}")]                              // no cmd
    [InlineData("{\"cmd\":\"getStatus\"}")]                 // no id
    [InlineData("{\"id\":1,\"cmd\":null}")]
    [InlineData("{\"id\":\"1\",\"cmd\":\"getStatus\"}")]
    [InlineData("{\"id\":1.5,\"cmd\":\"getStatus\"}")]
    [InlineData("{\"id\":1,\"CMD\":\"getStatus\"}")]        // property names are case-sensitive
    [InlineData("[1,2]")]
    [InlineData("\"getStatus\"")]
    public void PipeRequest_Malformed_Throws(string json) =>
        Assert.Throws<JsonException>(() => Read<PipeRequest>(json));

    [Fact]
    public void PipeRequest_ArgsAreOptional()
    {
        Assert.Null(Read<PipeRequest>("{\"id\":2,\"cmd\":\"getStatus\"}")!.Args);
        Assert.Null(Read<PipeRequest>("{\"id\":2,\"cmd\":\"getStatus\",\"args\":null}")!.Args);
    }

    [Theory]
    [InlineData("{\"id\":1,\"cmd\":\"getStatus\",\"cmd\":\"installUpdate\"}")]
    [InlineData("{\"id\":1,\"id\":2,\"cmd\":\"getStatus\"}")]
    public void DuplicateProperty_IsRefused_NotLastOneWins(string json) =>
        Assert.Throws<JsonException>(() => Read<PipeRequest>(json));

    [Fact]
    public void DuplicateProperty_InsideArgs_IsRefused() =>
        Assert.Throws<JsonException>(() =>
            Args<SetEnabledArgs>("{\"id\":1,\"cmd\":\"setEnabled\",\"args\":{\"enabled\":false,\"enabled\":true}}"));

    [Fact]
    public void UnknownProperties_AreIgnored()   // forward compatibility; nothing reads them, so a "path" key gains nothing
    {
        var a = Args<SetEnabledArgs>("{\"id\":1,\"cmd\":\"setEnabled\",\"args\":{\"enabled\":true,\"path\":\"C:/x\"},\"extra\":1}");
        Assert.True(a.Enabled);
    }

    [Fact]
    public void NullableMembers_MayBeOmittedOrNull()
    {
        var omitted = Read<VoiceReportArgs>("{\"state\":\"unknown\",\"inCall\":false,\"source\":\"none\"}")!;
        var explicitNull = Read<VoiceReportArgs>("{\"state\":\"unknown\",\"inCall\":false,\"pingMs\":null,\"source\":\"none\"}")!;   // what the mod sends
        Assert.Null(omitted.PingMs);
        Assert.Equal(omitted, explicitNull);

        var check = Read<CheckResult>("{\"targetId\":\"cdn\",\"ok\":false,\"latencyMs\":null,\"bytes\":0,\"error\":null}")!;
        Assert.Null(check.LatencyMs);
        Assert.Null(check.Error);
    }

    [Theory]
    [InlineData("{\"inCall\":true,\"source\":\"dom\"}")]                          // state missing: must not default to Unknown silently
    [InlineData("{\"state\":\"connected\",\"inCall\":true}")]                      // source missing
    [InlineData("{\"state\":\"bogus\",\"inCall\":true,\"source\":\"dom\"}")]
    [InlineData("{\"state\":\"3\",\"inCall\":true,\"source\":\"dom\"}")]
    [InlineData("{\"state\":null,\"inCall\":true,\"source\":\"dom\"}")]
    public void VoiceReportArgs_Malformed_Throws(string json) =>
        Assert.Throws<JsonException>(() => Read<VoiceReportArgs>(json));

    [Theory]
    [InlineData("{\"probeId\":\"p\"}")]
    [InlineData("{\"probeId\":\"p\",\"checks\":null}")]
    [InlineData("{\"probeId\":\"p\",\"checks\":[{\"targetId\":\"api\"}]}")]
    public void ProbeResultArgs_Malformed_Throws(string json) =>
        Assert.Throws<JsonException>(() => Read<ProbeResultArgs>(json));

    [Fact]
    public void ListElements_NullIsNotRejected_ConsumersMustSkipIt()   // known System.Text.Json limit: element nullability is not enforced
    {
        var r = Read<ProbeResultArgs>("{\"probeId\":\"p\",\"checks\":[null]}")!;
        Assert.Null(Assert.Single(r.Checks));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"key\":\"autoOn\"}")]
    public void SetSettingArgs_NeedsKeyAndValue(string json) =>
        Assert.Throws<JsonException>(() => Read<SetSettingArgs>(json));

    [Fact]
    public void SetSettingArgs_ValueKeepsItsJsonKind()   // the handler (M10) checks the kind per key
    {
        Assert.Equal(JsonValueKind.True, Read<SetSettingArgs>("{\"key\":\"autoOn\",\"value\":true}")!.Value.ValueKind);
        Assert.Equal(JsonValueKind.String, Read<SetSettingArgs>("{\"key\":\"updateMode\",\"value\":\"auto\"}")!.Value.ValueKind);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"schema\":1,\"autoOn\":true,\"failover\":true,\"updateMode\":\"offer\",\"includeCloudflareEch\":false}")]                 // users missing
    [InlineData("{\"schema\":1,\"autoOn\":true,\"failover\":true,\"updateMode\":\"offer\",\"includeCloudflareEch\":false,\"users\":null}")]
    public void Config_Incomplete_Throws(string json) =>
        Assert.Throws<JsonException>(() => Read<TunnelConfig>(json));

    [Fact]
    public void Defaults_RoundTrip()
    {
        var cfg = Read<TunnelConfig>(JsonSerializer.Serialize(TunnelConfig.Default, TunnelJson.Options))!;
        Assert.Equal(TunnelConfig.Default with { Users = cfg.Users }, cfg);
        Assert.Empty(cfg.Users);

        var st = Read<TunnelState>(JsonSerializer.Serialize(TunnelState.Default, TunnelJson.Options))!;
        Assert.Null(st.LastProbe);
        Assert.Empty(st.RejectedVersions);
    }

    [Fact]
    public void Options_AreReadOnly() => Assert.True(TunnelJson.Options.IsReadOnly);

    [Fact]
    public void AnonymousResults_StillSerialize() =>   // handlers and tests reply with ad-hoc objects
        Assert.Equal("{\"echo\":\"getStatus\"}", JsonSerializer.Serialize<object>(new { echo = "getStatus", skipped = (string?)null }, TunnelJson.Options));
}
