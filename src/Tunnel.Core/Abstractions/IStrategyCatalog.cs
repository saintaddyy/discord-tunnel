namespace Tunnel.Core.Abstractions;

/// <summary>Parses the strategy .bat files of one zapret version folder (M1).</summary>
public interface IStrategyCatalog
{
    IReadOnlyList<StrategyInfo> Load(string versionDir, HostlistOptions options);
}
