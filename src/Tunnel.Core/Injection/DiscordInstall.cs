using Tunnel.Contracts.Protocol;

namespace Tunnel.Core.Injection;

/// <summary>One Discord variant found under a user's <c>%LOCALAPPDATA%</c>.</summary>
/// <param name="Root"><c>%LOCALAPPDATA%\Discord[PTB|Canary]</c>.</param>
/// <param name="LatestAppVersion">Highest <c>app-&lt;ver&gt;</c> by <see cref="Version"/>, or null when there is none.</param>
/// <param name="IndexFiles">Every core-module <c>index.js</c> of every <c>app-*</c> folder, oldest app first.</param>
/// <param name="VencordDetected"><c>resources\_app.asar</c> next to <c>resources\app.asar</c> in some <c>app-*</c> folder.</param>
public sealed record DiscordInstall(DiscordVariant Variant, string Root, string? LatestAppVersion, IReadOnlyList<string> IndexFiles, bool VencordDetected);
