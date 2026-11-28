using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Tunnel.Contracts;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Control;

namespace Tunnel.Platform.Pipes;

/// <summary>
/// The service side of <c>\\.\pipe\Tunnel</c> (spec 7.2). NDJSON requests in, replies and events out.
/// <para>
/// Name ownership: the first instance is created with <see cref="PipeOptions.FirstPipeInstance"/> (failure →
/// <see cref="PipeNameTakenException"/>), and from then on at least one instance exists until <see cref="DisposeAsync"/>, so no other
/// process can create the name as its own first instance and pose as the service. A spare listening instance is created
/// <i>before</i> a connected one is handed to its session; when a session ends and there is no spare (all
/// <see cref="MaxClients"/> were busy, or creating the spare failed), the ended instance is disconnected and reused as the
/// listener instead of being closed.
/// </para>
/// <para>
/// Per line: strict parse (<see cref="TunnelJson.Options"/>, once) → known command → <see cref="Commands.IsAllowed"/> for the
/// client's kind → in-flight cap per client → <see cref="RestartRateLimiter"/> → handler. Handlers run concurrently (a probe
/// is answered while the same client reports probe results). The server never impersonates the client.
/// </para>
/// </summary>
public sealed class ControlPipeServer(
    string pipeName,
    Func<PipeSecurity> security,
    IClientAuthorizer authorizer,
    ICommandHandler handler,
    RestartRateLimiter limiter,
    ILogger<ControlPipeServer> log) : IAsyncDisposable
{
    public const int MaxClients = 16;

    /// <summary>Requests of one client being handled at once; more → <see cref="ErrorCodes.Busy"/>.</summary>
    public const int MaxInFlightPerClient = 8;

    /// <summary>A client that does not read its replies/events for this long is dropped (it would stall broadcasts).</summary>
    internal static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(5);

    private readonly CancellationTokenSource stop = new();
    private readonly object gate = new();
    private readonly HashSet<NamedPipeServerStream> instances = [];
    private readonly List<Task> loops = [];
    private readonly ConcurrentDictionary<string, Session> sessions = new(StringComparer.Ordinal);
    private int busyInstances;
    private bool listening;
    private bool started;
    private bool disposed;
    private long nextConnection;

    public IReadOnlyList<ClientInfo> Clients => sessions.Values.Select(s => s.Info).ToList();

    public Task StartAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (started)
                throw new InvalidOperationException("Already started");
        }

        NamedPipeServerStream first;
        try
        {
            first = CreateInstance(firstInstance: true);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            throw new PipeNameTakenException(pipeName, e);
        }

        lock (gate)
        {
            started = true;
            listening = true;
        }
        StartLoop(first);
        log.LogInformation("Control pipe {Pipe} listening", pipeName);
        return Task.CompletedTask;
    }

    public Task BroadcastAsync(string evt, object data)
    {
        var message = new PipeEvent(evt, ToElement(data));
        return Task.WhenAll(sessions.Values.Select(s => s.SendAsync(message)));
    }

    public Task SendAsync(string connectionId, string evt, object data) =>
        sessions.TryGetValue(connectionId, out var s) ? s.SendAsync(new PipeEvent(evt, ToElement(data))) : Task.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        Task[] running;
        lock (gate)
        {
            if (disposed)
                return;
            disposed = true;
            running = [.. loops];
        }
        stop.Cancel();
        NamedPipeServerStream[] open;
        lock (gate)
            open = [.. instances];
        foreach (var p in open)
            p.Dispose();   // unblocks WaitForConnection and reads
        try
        {
            await Task.WhenAll(running).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            log.LogDebug(e, "Pipe loop ended with an error during shutdown");
        }
        stop.Dispose();
    }

    private NamedPipeServerStream CreateInstance(bool firstInstance) =>
        NamedPipeServerStreamAcl.Create(
            pipeName,
            PipeDirection.InOut,
            NamedPipeServerStream.MaxAllowedServerInstances,   // the client cap is enforced here; a spare may briefly be the 17th instance
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | (firstInstance ? PipeOptions.FirstPipeInstance : PipeOptions.None),
            inBufferSize: 64 * 1024,
            outBufferSize: 64 * 1024,   // 0 would make every write wait for the client to read
            security());

    private void StartLoop(NamedPipeServerStream pipe)
    {
        lock (gate)
        {
            if (disposed)
            {
                pipe.Dispose();
                return;
            }
            instances.Add(pipe);
            loops.RemoveAll(t => t.IsCompleted);
            loops.Add(Task.Run(() => InstanceLoopAsync(pipe)));
        }
    }

    /// <summary>Creates the spare listening instance unless one exists or all client slots are taken. False when none exists afterwards.</summary>
    private bool TryStartListener()
    {
        lock (gate)
        {
            if (listening)
                return true;
            if (disposed || busyInstances >= MaxClients)
                return false;
            listening = true;
        }
        try
        {
            StartLoop(CreateInstance(firstInstance: false));
            return true;
        }
        catch (Exception e)
        {
            lock (gate)
                listening = false;
            log.LogWarning(e, "Could not create a spare instance of pipe {Pipe}", pipeName);
            return false;
        }
    }

    private async Task InstanceLoopAsync(NamedPipeServerStream pipe)
    {
        try
        {
            while (true)
            {
                var connected = false;
                try
                {
                    await pipe.WaitForConnectionAsync(stop.Token).ConfigureAwait(false);
                    connected = true;
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested)
                {
                    return;
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
                catch (IOException e)
                {
                    log.LogDebug(e, "Client went away before it was accepted");   // e.g. ERROR_NO_DATA
                }

                lock (gate)
                {
                    listening = false;
                    busyInstances++;
                }
                TryStartListener();   // the replacement exists before this connection is looked at

                if (connected)
                {
                    try
                    {
                        await RunSessionAsync(pipe).ConfigureAwait(false);
                    }
                    catch (Exception e)
                    {
                        log.LogError(e, "Pipe session failed");
                    }
                }

                bool reuse;
                lock (gate)
                {
                    busyInstances--;
                    reuse = !listening && !disposed;
                    if (reuse)
                        listening = true;
                }
                if (!reuse)
                    return;   // another instance listens: this one may close

                try
                {
                    pipe.Disconnect();
                }
                catch (Exception e) when (e is IOException or InvalidOperationException or ObjectDisposedException)
                {
                    lock (gate)
                        listening = false;
                    if (!TryStartListener())
                        log.LogError(e, "Pipe {Pipe}: could neither reuse nor replace an instance", pipeName);
                    return;
                }
            }
        }
        finally
        {
            lock (gate)
                instances.Remove(pipe);
            pipe.Dispose();
        }
    }

    private async Task RunSessionAsync(NamedPipeServerStream pipe)
    {
        if (!PipeNative.GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var pid))
        {
            log.LogWarning("Pipe client refused: process id unreadable");
            return;
        }

        var id = "c" + Interlocked.Increment(ref nextConnection);
        ClientInfo? info = null;
        try
        {
            info = authorizer.Authorize(id, (int)pid);
        }
        catch (Exception e)
        {
            log.LogError(e, "Client authorizer failed for pid {Pid}", pid);
        }
        if (info is null)
        {
            log.LogWarning("Pipe client refused: pid {Pid}, image {Image}", pid, ProcessIdentity.ImagePath((int)pid) ?? "?");
            return;
        }

        var session = new Session(info, pipe, stop.Token);
        sessions[id] = session;
        log.LogInformation("Pipe client {Id} connected: {Kind}, pid {Pid}", id, info.Kind, pid);
        try
        {
            try
            {
                handler.OnConnected(info);
            }
            catch (Exception e)
            {
                log.LogError(e, "OnConnected failed");
            }
            await ReadLoopAsync(session, pipe).ConfigureAwait(false);
        }
        catch (InvalidDataException e)
        {
            log.LogWarning("Pipe client {Id} dropped: {Reason}", id, e.Message);
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException)
        {
            log.LogDebug(e, "Pipe client {Id} read ended", id);
        }
        finally
        {
            sessions.TryRemove(id, out _);
            await session.CloseAsync().ConfigureAwait(false);
            log.LogInformation("Pipe client {Id} disconnected", id);
            try
            {
                handler.OnDisconnected(info);
            }
            catch (Exception e)
            {
                log.LogError(e, "OnDisconnected failed");
            }
        }
    }

    private async Task ReadLoopAsync(Session session, Stream pipe)
    {
        var reader = new NdjsonReader(pipe);
        while (await reader.ReadLineAsync(session.Token).ConfigureAwait(false) is { } line)
        {
            var refusal = Check(session, line, out var request);
            if (refusal is not null)
            {
                await session.SendAsync(refusal).ConfigureAwait(false);   // awaited: a flooding client is slowed by its own replies
                continue;
            }
            _ = Task.Run(() => HandleAsync(session, request!));
        }
    }

    /// <summary>Returns the error reply, or null with <paramref name="request"/> set and an in-flight slot taken.</summary>
    private PipeReply? Check(Session session, string line, out PipeRequest? request)
    {
        request = null;
        PipeRequest? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<PipeRequest>(line, TunnelJson.Options);
        }
        catch (JsonException)
        {
            parsed = null;
        }
        if (parsed is null)
            return Error(EchoId(line), ErrorCodes.BadRequest, "Malformed request");

        if (!Commands.All.Contains(parsed.Cmd))
            return Error(parsed.Id, ErrorCodes.UnknownCommand, "Unknown command");
        if (!Commands.IsAllowed(session.Info.Kind, parsed.Cmd))
            return Error(parsed.Id, ErrorCodes.NotAllowed, "Not allowed for this client");
        if (!session.TryBeginRequest())
            return Error(parsed.Id, ErrorCodes.Busy, "Too many requests in progress");
        if (!limiter.TryAcquire(parsed.Cmd))
        {
            session.EndRequest();
            return Error(parsed.Id, ErrorCodes.RateLimited, "Too many requests, try again later");
        }
        request = parsed;
        return null;
    }

    private async Task HandleAsync(Session session, PipeRequest request)
    {
        PipeReply reply;
        try
        {
            var result = await handler.HandleAsync(session.Info, request, session.Token).ConfigureAwait(false);
            reply = new PipeReply(request.Id, true, result is null ? null : ToElement(result), null);
        }
        catch (CommandException e) when (ErrorCodes.All.Contains(e.Code))
        {
            reply = Error(request.Id, e.Code, e.Message);
        }
        catch (OperationCanceledException) when (session.Token.IsCancellationRequested)
        {
            return;   // client gone or server stopping: nobody to answer
        }
        catch (Exception e)
        {
            log.LogError(e, "Command {Cmd} failed", request.Cmd);
            reply = Error(request.Id, ErrorCodes.Internal, "Internal error");
        }
        finally
        {
            session.EndRequest();
        }
        await session.SendAsync(reply).ConfigureAwait(false);
    }

    private static PipeReply Error(int id, string code, string message) => new(id, false, null, new PipeError(code, message));

    /// <summary>The <c>id</c> of a line that failed strict parsing, if it is a JSON object with an integer id (so the client can match the error); else 0.</summary>
    private static int EchoId(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("id", out var id)
                && id.ValueKind == JsonValueKind.Number
                && id.TryGetInt32(out var n) ? n : 0;
        }
        catch (JsonException)
        {
            return 0;
        }
    }

    private static JsonElement ToElement(object o) => JsonSerializer.SerializeToElement(o, o.GetType(), TunnelJson.Options);

    /// <summary>One authorized connection. Writes stop for good once <see cref="CloseAsync"/> ran (the instance may be reused).</summary>
    private sealed class Session
    {
        private readonly CancellationTokenSource cts;
        private readonly SemaphoreSlim sendGate = new(1, 1);
        private readonly NdjsonWriter writer;
        private volatile bool closed;
        private int inFlight;
        private int ctsDisposed;

        public Session(ClientInfo info, Stream pipe, CancellationToken serverStop)
        {
            Info = info;
            writer = new NdjsonWriter(pipe);
            cts = CancellationTokenSource.CreateLinkedTokenSource(serverStop);
            Token = cts.Token;
        }

        public ClientInfo Info { get; }

        /// <summary>Cancelled when the client is gone, is dropped, or the server stops. Passed to the handler.</summary>
        public CancellationToken Token { get; }

        public bool TryBeginRequest()
        {
            if (Interlocked.Increment(ref inFlight) <= MaxInFlightPerClient)
                return true;
            Interlocked.Decrement(ref inFlight);
            return false;
        }

        public void EndRequest()
        {
            if (Interlocked.Decrement(ref inFlight) == 0 && closed)
                DisposeCts();
        }

        /// <summary>The linked source holds a registration on the server's token: release it once closed and no handler runs.</summary>
        private void DisposeCts()
        {
            if (Interlocked.Exchange(ref ctsDisposed, 1) == 0)
                cts.Dispose();
        }

        public async Task SendAsync(object message)
        {
            await sendGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (closed)
                    return;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                timeout.CancelAfter(WriteTimeout);
                await writer.WriteAsync(message, timeout.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException)
            {
                cts.Cancel();   // a client that cannot take a line is dropped; the read loop ends
            }
            finally
            {
                sendGate.Release();
            }
        }

        public async Task CloseAsync()
        {
            cts.Cancel();
            await sendGate.WaitAsync().ConfigureAwait(false);
            closed = true;
            sendGate.Release();
            if (Volatile.Read(ref inFlight) == 0)
                DisposeCts();
        }
    }
}
