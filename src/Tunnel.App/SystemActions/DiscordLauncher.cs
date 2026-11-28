using System.IO;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Injection;
using Tunnel.Platform.Users;

namespace Tunnel.App.SystemActions;

public sealed class DiscordLauncher : IDiscordLauncher
{
    public static string ExplorerExe => Path.Combine(Path.GetDirectoryName(Environment.SystemDirectory)!, "explorer.exe");

    public static string ShortcutPath(InteractiveUserInfo user, DiscordVariant v) =>
        Path.Combine(user.RoamingAppData, "Microsoft", "Windows", "Start Menu", "Programs", "Discord Inc", v switch
        {
            DiscordVariant.Stable => "Discord.lnk",
            DiscordVariant.Ptb => "Discord PTB.lnk",
            DiscordVariant.Canary => "Discord Canary.lnk",
            _ => throw new ArgumentOutOfRangeException(nameof(v)),
        });

    public static LaunchPlan Plan(string ownSid, InteractiveUserInfo user, DiscordVariant v)
    {
        if (string.Equals(ownSid, user.Sid, StringComparison.OrdinalIgnoreCase))
            return new LaunchPlan(LaunchKind.ShellAsSameUser, ExplorerExe, [ShortcutPath(user, v)], null);

        var root = DiscordLocator.Root(user.LocalAppData, v);
        var image = v switch
        {
            DiscordVariant.Stable => "Discord.exe",
            DiscordVariant.Ptb => "DiscordPTB.exe",
            _ => "DiscordCanary.exe",
        };
        return new LaunchPlan(LaunchKind.UserToken, Path.Combine(root, "Update.exe"), ["--processStart", image], root);
    }

    public bool Launch(InteractiveUserInfo user, DiscordVariant v)
    {
        var own = WindowsIdentity.GetCurrent().User?.Value ?? "";
        var plan = Plan(own, user, v);
        try
        {
            return plan.Kind == LaunchKind.ShellAsSameUser ? LaunchThroughShell(plan) : LaunchWithUserToken(plan, user.Sid);
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException)
        {
            return false;
        }
    }

    private static bool LaunchThroughShell(LaunchPlan plan)
    {
        if (!File.Exists(plan.Arguments[0]))
            return false;
        var psi = new ProcessStartInfo(plan.FileName) { UseShellExecute = false };
        psi.ArgumentList.Add(plan.Arguments[0]);
        using var p = Process.Start(psi);
        return p is not null;
    }

    private static bool LaunchWithUserToken(LaunchPlan plan, string sid)
    {
        if (!File.Exists(plan.FileName))
            return false;
        var primary = UserPrimaryToken(sid);
        if (primary == 0)
            return false;
        nint env = 0;
        try
        {
            if (!NativeMethods.CreateEnvironmentBlock(out env, primary, false))
                env = 0;
            var si = new NativeMethods.StartupInfo { cb = Marshal.SizeOf<NativeMethods.StartupInfo>(), lpDesktop = @"winsta0\default" };
            var cmd = "\"" + plan.FileName + "\" " + string.Join(' ', plan.Arguments);
            if (!NativeMethods.CreateProcessWithTokenW(primary, 0, plan.FileName, cmd,
                    env != 0 ? NativeMethods.CreateUnicodeEnvironment : 0, env, plan.WorkingDirectory, ref si, out var pi))
                return false;
            NativeMethods.CloseHandle(pi.hThread);
            NativeMethods.CloseHandle(pi.hProcess);
            return true;
        }
        finally
        {
            if (env != 0)
                NativeMethods.DestroyEnvironmentBlock(env);
            NativeMethods.CloseHandle(primary);
        }
    }

    /// <summary>A primary token duplicated from the user's own explorer.exe (un-elevated by construction).</summary>
    private static nint UserPrimaryToken(string sid)
    {
        foreach (var p in Process.GetProcessesByName("explorer"))
        {
            using (p)
            {
                if (!string.Equals(NativeMethods.ProcessOwnerSid(p.Id), sid, StringComparison.OrdinalIgnoreCase))
                    continue;
                var process = NativeMethods.OpenProcess(NativeMethods.ProcessQueryLimitedInformation, false, p.Id);
                if (process == 0)
                    continue;
                try
                {
                    if (!NativeMethods.OpenProcessToken(process, NativeMethods.TokenDuplicate | NativeMethods.TokenQuery, out var token))
                        continue;
                    try
                    {
                        const uint access = NativeMethods.TokenAssignPrimary | NativeMethods.TokenDuplicate | NativeMethods.TokenQuery |
                            NativeMethods.TokenAdjustDefault | NativeMethods.TokenAdjustSessionId;
                        if (NativeMethods.DuplicateTokenEx(token, access, 0, NativeMethods.SecurityImpersonation, NativeMethods.TokenTypePrimary, out var dup))
                            return dup;
                    }
                    finally
                    {
                        NativeMethods.CloseHandle(token);
                    }
                }
                finally
                {
                    NativeMethods.CloseHandle(process);
                }
            }
        }
        return 0;
    }
}
