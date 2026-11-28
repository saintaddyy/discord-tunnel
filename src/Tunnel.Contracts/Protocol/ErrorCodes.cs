namespace Tunnel.Contracts.Protocol;

public static class ErrorCodes
{
    public const string BadRequest = "badRequest", UnknownCommand = "unknownCommand",
        UnknownStrategy = "unknownStrategy", RateLimited = "rateLimited", Busy = "busy", CallActive = "callActive",
        NotAvailable = "notAvailable", Conflict = "conflict", DiscordNotRunning = "discordNotRunning", Internal = "internal",
        NotAllowed = "notAllowed";
    // Conflict: startProbe / setEnabled(true) while a conflicting service or process is present.
    // DiscordNotRunning: setEnabled while no Discord process exists (bypass never runs with Discord closed).
    // NotAllowed: the command exists but this client kind may not send it (Commands.IsAllowed), e.g. installUpdate from the
    //   unelevated Tunnel window (ClientKind.App), or hello / reportVoice / reportProbeResult from a non-Discord client.
    // The mod adds one client-side code that never travels on the pipe: "notConnected".

    public static readonly IReadOnlyList<string> All =
        [BadRequest, UnknownCommand, UnknownStrategy, RateLimited, Busy, CallActive, NotAvailable, Conflict, DiscordNotRunning, Internal, NotAllowed];
}
