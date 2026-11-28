using Tunnel.Contracts.Protocol;
using Tunnel.Core.Probing;
using Xunit.Abstractions;

namespace Tunnel.Core.Tests.Probing;

/// <summary>Real network, no admin. Run by hand: dotnet test tests/Tunnel.Core.Tests --filter "FullyQualifiedName~LiveTargetsTests".</summary>
[Trait("Category", "Manual")]
public class LiveTargetsTests(ITestOutputHelper output)
{
    [Fact]
    public async Task AllTargets_Ok_DownloadStopsEarly()
    {
        var checker = new ServiceProbeChecker(ProbeTargets.All, TimeSpan.FromSeconds(8));
        var results = await checker.RunAsync([.. ProbeTargets.All.Select(t => t.Id)], default);
        foreach (var r in results)
            output.WriteLine($"{r.TargetId}: ok={r.Ok} ms={r.LatencyMs} bytes={r.Bytes} err={r.Error}");
        Assert.All(results, r => Assert.True(r.Ok, $"{r.TargetId}: {r.Error}"));
        var download = results.Single(r => r.TargetId == "download");
        Assert.InRange(download.Bytes, 65_536, 65_536 + 64 * 1024);
    }
}
