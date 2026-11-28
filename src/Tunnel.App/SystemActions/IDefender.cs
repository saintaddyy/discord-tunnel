namespace Tunnel.App.SystemActions;

/// <summary>Microsoft Defender folder exclusion (decision 16: only <c>%ProgramData%\Tunnel\zapret</c>).</summary>
public interface IDefender
{
    /// <summary>Throws <see cref="DefenderUnavailableException"/> when Defender cannot do it (third-party antivirus, policy, no cmdlet).</summary>
    void AddExclusion(string path);

    /// <summary>Throws <see cref="DefenderUnavailableException"/> on failure.</summary>
    void RemoveExclusion(string path);
}

/// <summary>Defender refused or is not available. The installer turns this into a warning, never an install failure.</summary>
public sealed class DefenderUnavailableException(string message, Exception? inner = null) : Exception(message, inner);
