using System.ComponentModel;
using System.Diagnostics;
using System.Management;
using Tunnel.Contracts.Config;
using Tunnel.Core.Zapret;

namespace Tunnel.Platform.Zapret;

/// <summary>
/// Reads the setting via WMI <c>root\StandardCimv2 MSFT_NetTCPSetting</c> (locale-independent, no admin needed) and
/// writes it with <c>&lt;System32&gt;\netsh.exe</c> (absolute path, never a bare name).
/// </summary>
public sealed class TcpTimestamps : ITcpTimestamps
{
    /// <summary>netsh answers in well under a second; the service calls it on its single work loop, so the bound is short.</summary>
    private static readonly TimeSpan NetshTimeout = TimeSpan.FromSeconds(10);

    internal static string NetshPath => Path.Combine(Environment.SystemDirectory, "netsh.exe");

    public TcpTimestampsMode? Get()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\StandardCimv2",
                "SELECT Timestamps FROM MSFT_NetTCPSetting WHERE SettingName='Internet'");
            using var results = searcher.Get();
            foreach (var o in results)
            {
                using (o)
                {
                    return Map(o["Timestamps"]);
                }
            }
            return null;
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    public void Set(TcpTimestampsMode mode)
    {
        var psi = new ProcessStartInfo(NetshPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in BuildArgs(mode)) psi.ArgumentList.Add(a);

        using var p = Process.Start(psi) ?? throw new InvalidOperationException("netsh did not start");
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(NetshTimeout))
        {
            try { p.Kill(); } catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
            throw new InvalidOperationException("netsh timed out");
        }
        if (p.ExitCode != 0)
            throw new InvalidOperationException($"netsh exited with code {p.ExitCode}: {(stderr.Result + " " + stdout.Result).Trim()}");
    }

    /// <summary><c>Allowed</c> is written as <c>default</c>, the only spelling the netsh synopsis lists for it.</summary>
    public static IReadOnlyList<string> BuildArgs(TcpTimestampsMode mode) =>
        ["interface", "tcp", "set", "global", "timestamps=" + mode switch
        {
            TcpTimestampsMode.Enabled => "enabled",
            TcpTimestampsMode.Disabled => "disabled",
            TcpTimestampsMode.Allowed => "default",
            _ => throw new ArgumentOutOfRangeException(nameof(mode)),
        }];

    /// <summary>WMI value: 0 → Disabled, 1 → Enabled, 2 → Allowed; anything else → null.</summary>
    internal static TcpTimestampsMode? Map(object? raw)
    {
        long? v = raw switch
        {
            byte b => b,
            sbyte sb => sb,
            ushort us => us,
            short s => s,
            uint ui => ui,
            int i => i,
            ulong ul when ul <= int.MaxValue => (long)ul,
            long l => l,
            _ => null,
        };
        return v switch
        {
            0 => TcpTimestampsMode.Disabled,
            1 => TcpTimestampsMode.Enabled,
            2 => TcpTimestampsMode.Allowed,
            _ => null,
        };
    }
}
