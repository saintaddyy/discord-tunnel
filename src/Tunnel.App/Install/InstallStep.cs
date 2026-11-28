namespace Tunnel.App.Install;

/// <summary>The install steps in their fixed order (spec 7.4). <see cref="DownloadZapret"/> is skipped when the pinned version is installed intact.</summary>
public enum InstallStep { CloseDiscord, DefenderExclusion, CreateFolder, DownloadZapret, CopyFiles, InstallMod, WriteConfig, RegisterService, ConflictCheck, Probe, Patch, LaunchDiscord, Done }
