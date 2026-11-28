using Tunnel.Contracts.Protocol;

namespace Tunnel.Core.Abstractions;

/// <summary>Finds other DPI-bypass services/processes from the hardcoded conflict list (M2).</summary>
public interface IConflictScanner
{
    IReadOnlyList<ConflictInfo> Scan();

    /// <summary>Only ids returned by the last <see cref="Scan"/>.</summary>
    Task<bool> StopAsync(string conflictId);
}
