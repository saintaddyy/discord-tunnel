using System.IO;
using System.Text.Json;
using Tunnel.Contracts;
using Tunnel.Contracts.Protocol;
using Tunnel.Platform.Pipes;

namespace Tunnel.App.Install;

/// <summary>
/// Wraps M4's <see cref="ControlPipeClient"/>: the app (elevated or not) talks only to a pipe whose server is the installed
/// service exe (or, unelevated, a session-0 SYSTEM/Administrators pipe; see <c>PipeServerCheck</c>). No extra image check here.
/// </summary>
public sealed class PipeControlClient : IControlClient
{
    private readonly ControlPipeClient pipe;

    public PipeControlClient(TunnelPaths paths, string pipeName = TunnelConstants.PipeName)
    {
        pipe = new ControlPipeClient(pipeName, expectedServerImage: paths.ServiceExe);
        pipe.EventReceived += OnEvent;
        pipe.Disconnected += () => Disconnected?.Invoke();
    }

    public event Action<StatusDto>? StatusReceived;
    public event Action? Disconnected;

    public Task ConnectAsync(TimeSpan timeout, CancellationToken ct) => pipe.ConnectAsync(timeout, ct);

    public Task<StatusDto> GetStatusAsync(CancellationToken ct) => SendAsync(Commands.GetStatus, null, ct);

    public async Task<StatusDto> SendAsync(string cmd, object? args, CancellationToken ct)
    {
        var result = await pipe.SendAsync(cmd, args, ct).ConfigureAwait(false)
            ?? throw new InvalidDataException($"'{cmd}' returned no status");
        return result.Deserialize<StatusDto>(TunnelJson.Options) ?? throw new InvalidDataException($"'{cmd}' returned null");
    }

    public async Task<string> BuildDiagnosticsAsync(CancellationToken ct)
    {
        var result = await pipe.SendAsync(Commands.BuildDiagnostics, null, ct).ConfigureAwait(false)
            ?? throw new InvalidDataException("buildDiagnostics returned nothing");
        return (result.Deserialize<DiagnosticsResult>(TunnelJson.Options) ?? throw new InvalidDataException("buildDiagnostics returned null")).ZipPath;
    }

    private void OnEvent(PipeEvent e)
    {
        if (e.Event != Events.Status)
            return;
        try
        {
            if (e.Data.Deserialize<StatusDto>(TunnelJson.Options) is { } s)
                StatusReceived?.Invoke(s);
        }
        catch (JsonException)
        {
            // a status this build does not understand: ignore
        }
    }

    public ValueTask DisposeAsync() => pipe.DisposeAsync();
}
