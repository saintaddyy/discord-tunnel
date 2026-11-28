namespace Tunnel.Contracts.Protocol;

// All enums travel as camelCase strings (TunnelJson.Options), e.g. VoiceState.NoRoute -> "noRoute".

public enum VoiceState { Unknown, None, Connecting, Connected, Disconnected, NoRoute }

public enum Health { Green, Yellow, Red }

public enum BypassState { Off, Starting, On, Probing, Error }

public enum StatusReason
{
    Ok, DiscordNotRunning, ManualOff, NoInternet, DnsProblem, NoWorkingStrategy,
    Conflict, FilesMissing, WinwsExited, NoStrategySelected, UpdateNeedsNewerTunnel,
}

public enum UpdateMode { Offer, Auto }

/// <summary>NotConfigured: this build has no approved-versions address (<c>TunnelConstants.ApprovedVersionsUrl</c> is empty or invalid), so the
/// service never checks for zapret updates.</summary>
public enum UpdateState { Idle, Available, Downloading, Installing, NeedsNewerTunnel, NotApproved, Failed, NotConfigured }

public enum DiscordVariant { Stable, Ptb, Canary }

/// <summary>Who is on the other end of a pipe connection (decided by the service's client authorizer, M4).</summary>
public enum ClientKind
{
    /// <summary>Elevated administrator process (Tunnel.exe relaunched with runas for Install / Repair / Uninstall). All commands except the Discord-only ones.</summary>
    Installer,
    /// <summary>Discord.exe / DiscordPTB.exe / DiscordCanary.exe inside a registered Discord folder (the mod). All commands.</summary>
    Discord,
    /// <summary>Unelevated Tunnel window: the installed <c>%ProgramData%\Tunnel\Tunnel.exe</c> running as a registered user. Only <see cref="Commands.AppAllowed"/>.</summary>
    App,
}

public enum ProbeOutcome { Ok, Partial, Fail, Unsupported }

public enum ProbeKind { HttpGet, WebSocketHello }
