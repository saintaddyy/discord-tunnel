using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Tunnel.Contracts;

/// <summary>
/// The one JSON configuration for the pipe protocol, config.json and state.json.
/// Writing: camelCase names, enums as camelCase strings, nulls omitted, one line.
/// Reading is strict, so a C# non-nullable member really is present and non-null after deserialization:
/// <list type="bullet">
/// <item>a missing non-nullable member (<c>bool Enabled</c>, <c>string StrategyId</c>, a list) throws <see cref="JsonException"/>;</item>
/// <item>an explicit <c>null</c> for a non-nullable member throws <see cref="JsonException"/>;</item>
/// <item>a duplicated property name throws <see cref="JsonException"/> (no "last one wins");</item>
/// <item>enums are accepted only as strings, never as integers;</item>
/// <item>nullable members (<c>int? PingMs</c>, <c>string? Error</c>) may be omitted or null;</item>
/// <item>unknown properties are ignored (a newer peer may send more than an older one knows).</item>
/// </list>
/// Do not use these options for foreign JSON (GitHub API and the like): parse that with <see cref="JsonDocument"/>.
/// </summary>
public static class TunnelJson
{
    public static JsonSerializerOptions Options { get; } = Create();

    private static JsonSerializerOptions Create()
    {
        var o = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = false,
            RespectNullableAnnotations = true,
            AllowDuplicateProperties = false,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { RequireNonNullableMembers } },
        };
        // Enums only as camelCase strings; integers are refused so the pipe accepts one spelling only.
        o.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
        o.MakeReadOnly();
        return o;
    }

    /// <summary>Makes every settable member whose C# type does not admit null a required JSON property.</summary>
    private static void RequireNonNullableMembers(JsonTypeInfo info)
    {
        if (info.Kind != JsonTypeInfoKind.Object)
            return;
        foreach (var p in info.Properties)
        {
            var settable = p.Set is not null || p.AssociatedParameter is not null;
            if (settable && !p.IsSetNullable)
                p.IsRequired = true;
        }
    }
}
