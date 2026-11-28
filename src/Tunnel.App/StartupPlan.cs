namespace Tunnel.App;

public enum StartupPage
{
    /// <summary>Unelevated: landing page with one "Install" (UAC shield) button. Elevated: the full install page.</summary>
    Install,
    Repair,
    Uninstall,
    Control,
    RelaunchElevated,
}

public sealed record StartupDecision(StartupPage Page, string? Verb = null);

/// <summary>
/// What Tunnel.exe shows at start (owner decision 1: asInvoker; elevation only for Install / Repair / Uninstall). Exactly one
/// known argument counts; anything else is treated as no argument, so a stray command line never uninstalls silently.
/// </summary>
public static class StartupPlan
{
    public const string InstallVerb = "--install", RepairVerb = "--repair", UninstallVerb = "--uninstall";

    public static readonly IReadOnlyList<string> Verbs = [InstallVerb, RepairVerb, UninstallVerb];

    public static StartupDecision Decide(string[] args, bool isElevated, bool serviceExists)
    {
        var verb = args.Length == 1 && Verbs.Contains(args[0], StringComparer.Ordinal) ? args[0] : null;
        if (verb is null)
            return new StartupDecision(serviceExists ? StartupPage.Control : StartupPage.Install);
        if (!isElevated)
            return new StartupDecision(StartupPage.RelaunchElevated, verb);
        return new StartupDecision(verb switch
        {
            InstallVerb => StartupPage.Install,
            RepairVerb => StartupPage.Repair,
            _ => StartupPage.Uninstall,
        });
    }
}
