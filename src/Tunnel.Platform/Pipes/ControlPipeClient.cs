using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using Tunnel.Contracts;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Control;

namespace Tunnel.Platform.Pipes;

/// <summary>
/// C# client of the control pipe (the Tunnel window and the installer, M11). Connects with
/// <see cref="TokenImpersonationLevel.Identification"/>: the default level would let whoever owns the pipe name act as the
/// caller, and the caller may be the elevated (runas) Tunnel.exe. With <c>expectedServerImage</c> set (production:
/// <c>TunnelPaths.Default.ServiceExe</c>) the server process must run that exe. A client that may not read the server's image
/// path (the unelevated Tunnel window looking at the LocalSystem service) accepts a session-0 server whose pipe is owned by
/// SYSTEM or Administrators instead; see <see cref="PipeServerCheck"/>.
/// </summary>
public sealed class ControlPipeClient(string pipeName = TunnelConstants.PipeName, string? expectedServerImage = null) : IAsyncDisposable
{
    private readonly ConcurrentDictionary<int, TaskCompletionSource<PipeReply>> pending = new();
    private readonly CancellationTokenSource stop = new();
    private NamedPipeClientStream? pipe;
    private NdjsonWriter? writer;
    private Task? readLoop;
    private int nextId;
    private volatile bool closed;
    private int disposed;

    /// <summary>How long <see cref="SendAsync"/> waits for the reply before <see cref="TimeoutException"/>.</summary>
    public TimeSpan ReplyTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Unsolicited events (status, …). Raised on the read loop's thread; marshal to the UI thread yourself.</summary>
    public event Action<PipeEvent>? EventReceived;

    /// <summary>The connection ended without <see cref="DisposeAsync"/> (service stopped, pipe broken). Raised once.</summary>
    public event Action? Disconnected;

    public async Task ConnectAsync(TimeSpan timeout, CancellationToken ct)
    {
        if (pipe is not null)
            throw new InvalidOperationException("Already connected");

        var p = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        try
        {
            await p.ConnectAsync(timeout, ct).ConfigureAwait(false);
            if (expectedServerImage is not null && !PipeServerCheck.IsExpectedServer(p, expectedServerImage))
                throw new InvalidOperationException("pipe server is not Tunnel");
        }
        catch
        {
            await p.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        pipe = p;
        writer = new NdjsonWriter(p);
        readLoop = Task.Run(() => ReadLoopAsync(p));
    }

    /// <summary>Sends one command; returns the reply's <c>result</c> (null when absent). <c>ok:false</c> → <see cref="CommandException"/>.</summary>
    public async Task<JsonElement?> SendAsync(string cmd, object? args, CancellationToken ct)
    {
        if (writer is null)
            throw new InvalidOperationException("Not connected");
        if (closed)
            throw new IOException("Pipe closed");

        var id = Interlocked.Increment(ref nextId);
        var tcs = new TaskCompletionSource<PipeReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[id] = tcs;
        try
        {
            if (closed)
                throw new IOException("Pipe closed");
            var element = args is null ? (JsonElement?)null : JsonSerializer.SerializeToElement(args, args.GetType(), TunnelJson.Options);
            await writer.WriteAsync(new PipeRequest(id, cmd, element), ct).ConfigureAwait(false);
            var reply = await tcs.Task.WaitAsync(ReplyTimeout, ct).ConfigureAwait(false);
            if (reply.Ok)
                return reply.Result;
            throw new CommandException(reply.Error?.Code ?? ErrorCodes.Internal, reply.Error?.Message ?? "Request failed");
        }
        finally
        {
            pending.TryRemove(id, out _);
        }
    }

    private async Task ReadLoopAsync(Stream p)
    {
        try
        {
            var reader = new NdjsonReader(p, maxLineBytes: 1024 * 1024);
            while (await reader.ReadLineAsync(stop.Token).ConfigureAwait(false) is { } line)
                Dispatch(line);
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException or InvalidDataException)
        {
        }
        finally
        {
            closed = true;
            foreach (var id in pending.Keys)
            {
                if (pending.TryRemove(id, out var tcs))
                    tcs.TrySetException(new IOException("Pipe closed"));
            }
            if (Volatile.Read(ref disposed) == 0)
                Disconnected?.Invoke();
        }
    }

    private void Dispatch(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return;
            if (doc.RootElement.TryGetProperty("event", out _))
            {
                var ev = doc.RootElement.Deserialize<PipeEvent>(TunnelJson.Options);
                if (ev is null)
                    return;
                try
                {
                    EventReceived?.Invoke(ev);
                }
                catch (Exception)
                {
                    // a failing subscriber must not end the connection
                }
                return;
            }
            var reply = doc.RootElement.Deserialize<PipeReply>(TunnelJson.Options);
            if (reply is not null && pending.TryRemove(reply.Id, out var tcs))
                tcs.TrySetResult(reply);
        }
        catch (JsonException)
        {
            // a line this client does not understand (newer service): ignore it
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;
        stop.Cancel();
        if (pipe is not null)
            await pipe.DisposeAsync().ConfigureAwait(false);
        if (readLoop is not null)
            await readLoop.ConfigureAwait(false);
        stop.Dispose();
    }
}
