namespace Tunnel.Core.Updates;

/// <summary>Checks that a file carries a valid embedded Authenticode signature (real implementation: M8 Platform/Signing).</summary>
public interface IAuthenticodeVerifier
{
    bool IsValid(string filePath);
}
