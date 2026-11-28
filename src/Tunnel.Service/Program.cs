using Tunnel.Contracts;
using Tunnel.Core.Logging;
using Tunnel.Service;

// No configuration sources (no appsettings.json, no environment variables): nothing but the exe is read from disk as configuration.
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    DisableDefaults = true,
    ContentRootPath = AppContext.BaseDirectory,
});
builder.Services.AddWindowsService(o => o.ServiceName = TunnelConstants.ServiceName);
builder.Logging.ClearProviders();
builder.Logging.SetMinimumLevel(LogLevel.Information);
builder.Logging.AddProvider(new RollingFileLoggerProvider(TunnelPaths.Default.LogsDir, TimeProvider.System));
builder.Services.AddHostedService<TunnelWorker>();

using var host = builder.Build();
await host.RunAsync();
return Environment.ExitCode;
