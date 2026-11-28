namespace Tunnel.Core.Updates;

public static class VersionText
{
    /// <summary>Trims and strips one leading <c>v</c>/<c>V</c>. The caller still checks <c>TunnelPaths.IsSafeVersion</c>.</summary>
    public static string Normalize(string tag)
    {
        var t = (tag ?? "").Trim();
        return t.Length > 0 && t[0] is 'v' or 'V' ? t[1..] : t;
    }
}
