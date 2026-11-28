using System.Text;
using System.Text.Json;
using Tunnel.Contracts;
using Tunnel.Contracts.Protocol;
using Tunnel.Platform.Pipes;

namespace Tunnel.Platform.Tests.Pipes;

public class NdjsonTests
{
    /// <summary>Returns at most <c>chunk</c> bytes per read, so lines arrive split.</summary>
    private sealed class ChunkedStream(byte[] data, int chunk) : MemoryStream(data)
    {
        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(count, chunk));
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) =>
            base.ReadAsync(buffer, offset, Math.Min(count, chunk), ct);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) =>
            base.ReadAsync(buffer[..Math.Min(buffer.Length, chunk)], ct);
    }

    private static NdjsonReader Reader(string text, int chunk = 4096, int max = 65536) =>
        new(new ChunkedStream(Encoding.UTF8.GetBytes(text), chunk), max);

    [Fact]
    public async Task ReadsTwoLinesFromOneChunk()
    {
        var r = Reader("{\"a\":1}\n{\"b\":2}\n");
        Assert.Equal("{\"a\":1}", await r.ReadLineAsync(default));
        Assert.Equal("{\"b\":2}", await r.ReadLineAsync(default));
        Assert.Null(await r.ReadLineAsync(default));
    }

    [Fact]
    public async Task ReadsLineSplitAcrossChunks()
    {
        var r = Reader("{\"id\":7,\"cmd\":\"getStatus\"}\r\n{\"x\":\"Андрей\"}\n", chunk: 3);
        Assert.Equal("{\"id\":7,\"cmd\":\"getStatus\"}", await r.ReadLineAsync(default));
        Assert.Equal("{\"x\":\"Андрей\"}", await r.ReadLineAsync(default));
        Assert.Null(await r.ReadLineAsync(default));
    }

    [Fact]
    public async Task UnterminatedLastLine_IsNotReturned()
    {
        var r = Reader("{\"a\":1}\n{\"b\":");
        Assert.Equal("{\"a\":1}", await r.ReadLineAsync(default));
        Assert.Null(await r.ReadLineAsync(default));
    }

    [Fact]
    public async Task OversizedLine_Throws()
    {
        var r = Reader(new string('x', 65537) + "\n");
        await Assert.ThrowsAsync<InvalidDataException>(() => r.ReadLineAsync(default));
    }

    [Fact]
    public async Task OversizedLineWithoutNewline_Throws()
    {
        var r = Reader(new string('x', 70000), chunk: 1000);
        await Assert.ThrowsAsync<InvalidDataException>(() => r.ReadLineAsync(default));
    }

    [Fact]
    public async Task LineOfExactlyMax_IsAccepted()
    {
        var r = Reader(new string('x', 65536) + "\n");
        Assert.Equal(65536, (await r.ReadLineAsync(default))!.Length);
    }

    [Fact]
    public async Task NonAsciiRoundTrip()
    {
        var ms = new MemoryStream();
        await new NdjsonWriter(ms).WriteAsync(new PipeError("internal", "Андрей"), default);
        ms.Position = 0;
        var line = await new NdjsonReader(ms).ReadLineAsync(default);
        var back = JsonSerializer.Deserialize<PipeError>(line!, TunnelJson.Options)!;
        Assert.Equal("Андрей", back.Message);
    }

    [Fact]
    public async Task Writer_UsesTunnelJsonAndOneLine()
    {
        var ms = new MemoryStream();
        await new NdjsonWriter(ms).WriteAsync(new PipeReply(3, true, null, null), default);
        Assert.Equal("{\"id\":3,\"ok\":true}\n", Encoding.UTF8.GetString(ms.ToArray()));
    }

    [Fact]
    public async Task ConcurrentWrites_DoNotInterleave()
    {
        var ms = new MemoryStream();
        var w = new NdjsonWriter(ms);
        var big = new string('y', 5000);
        await Task.WhenAll(Enumerable.Range(0, 100).Select(i => Task.Run(() => w.WriteAsync(new PipeError("c" + i, big), default))));
        ms.Position = 0;
        var r = new NdjsonReader(ms);
        var codes = new HashSet<string>();
        while (await r.ReadLineAsync(default) is { } line)
            codes.Add(JsonSerializer.Deserialize<PipeError>(line, TunnelJson.Options)!.Code);
        Assert.Equal(100, codes.Count);
    }
}
