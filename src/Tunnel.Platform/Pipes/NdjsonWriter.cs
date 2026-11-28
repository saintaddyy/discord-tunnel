using System.Text.Json;
using Tunnel.Contracts;

namespace Tunnel.Platform.Pipes;

/// <summary>Writes one <see cref="TunnelJson.Options"/>-serialized object per line and flushes. Thread-safe: whole lines never interleave.</summary>
public sealed class NdjsonWriter(Stream s)
{
    private readonly SemaphoreSlim gate = new(1, 1);

    public async Task WriteAsync(object message, CancellationToken ct)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(message, message.GetType(), TunnelJson.Options);
        var line = new byte[bytes.Length + 1];
        bytes.CopyTo(line, 0);
        line[^1] = (byte)'\n';

        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await s.WriteAsync(line, ct).ConfigureAwait(false);
            await s.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }
}
