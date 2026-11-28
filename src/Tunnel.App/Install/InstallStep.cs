namespace Tunnel.App.Install;

/// <summary>The install steps in their fixed order (spec 7.4).</summary>
public enum InstallStep { CloseDiscord, DefenderExclusion, CreateFolder, CopyFiles, InstallMod, WriteConfig, RegisterService, ConflictCheck, Probe, Patch, LaunchDiscord, Done }
