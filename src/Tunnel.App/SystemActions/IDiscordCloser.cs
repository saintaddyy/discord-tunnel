using Tunnel.Contracts.Protocol;

namespace Tunnel.App.SystemActions;

/// <summary>Discord processes of one Windows user (the installer closes them, after asking, before it patches index.js).</summary>
public interface IDiscordCloser
{
    /// <summary>The variants that have at least one process owned by <paramref name="sid"/>.</summary>
    IReadOnlyCollection<DiscordVariant> RunningFor(string sid);

    void CloseAll(string sid);
}
