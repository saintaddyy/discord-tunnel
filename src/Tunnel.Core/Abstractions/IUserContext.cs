namespace Tunnel.Core.Abstractions;

/// <summary>Runs code as a logged-on Windows user (M5).</summary>
public interface IUserContext
{
    /// <summary>Impersonates the user's token; throws <see cref="UserNotLoggedOnException"/> if there is no token.</summary>
    T RunAs<T>(string sid, Func<T> action);
}

public sealed class UserNotLoggedOnException(string sid) : Exception(sid)
{
    public string Sid { get; } = sid;
}
