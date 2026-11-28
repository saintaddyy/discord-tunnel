using System.Net;
using Tunnel.Core.Probing;

namespace Tunnel.Core.Tests.Fakes;

public sealed class FakeDnsCheck : IDnsCheck
{
    public Dictionary<string, IReadOnlyList<IPAddress>> Answers { get; } = [];

    public IReadOnlyList<IPAddress> Default { get; set; } = [IPAddress.Parse("162.159.135.232")];

    public List<string> Queries { get; } = [];

    public Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken ct)
    {
        Queries.Add(host);
        return Task.FromResult(Answers.GetValueOrDefault(host, Default));
    }
}
