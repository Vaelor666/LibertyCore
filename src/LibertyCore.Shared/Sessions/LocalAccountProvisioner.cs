using System.Security.Cryptography;
using System.Text;

namespace LibertyCore.Shared.Sessions;

/// <summary>
/// Represents a deterministically provisioned local emulator account identity.
/// </summary>
public sealed record LocalAccountIdentity(
    string AccountId,
    Guid AccountGuid,
    string AccountName,
    string AuthProvider);

/// <summary>
/// Auto-provisions deterministic local developer accounts from platform login signals.
/// </summary>
public static class LocalAccountProvisioner
{
    public static LocalAccountIdentity ProvisionDeterministic(
        string? authProviderCode,
        string? deviceTag,
        string? authnToken)
    {
        string provider = string.IsNullOrWhiteSpace(authProviderCode)
            ? "local"
            : authProviderCode.Trim().ToLowerInvariant();

        string seed;
        if (!string.IsNullOrWhiteSpace(deviceTag))
        {
            seed = deviceTag.Trim().ToLowerInvariant();
        }
        else if (!string.IsNullOrWhiteSpace(authnToken))
        {
            byte[] tokenHash = SHA256.HashData(Encoding.UTF8.GetBytes(authnToken));
            seed = Convert.ToHexStringLower(tokenHash);
        }
        else
        {
            seed = "default-dev";
        }

        byte[] identityHash = SHA256.HashData(Encoding.UTF8.GetBytes($"libertycore:dev-account:{provider}:{seed}"));
        Span<byte> guidBytes = stackalloc byte[16];
        identityHash.AsSpan(0, 16).CopyTo(guidBytes);

        // Set RFC 4122 version 5 + variant bits so the Guid formats cleanly across parsers.
        guidBytes[6] = (byte)((guidBytes[6] & 0x0F) | 0x50);
        guidBytes[8] = (byte)((guidBytes[8] & 0x3F) | 0x80);

        var accountGuid = new Guid(guidBytes);
        string compactHex = accountGuid.ToString("N");
        string accountId = $"dev-{compactHex[..12]}";
        string accountName = $"LibertyDev_{compactHex[..6]}";

        return new LocalAccountIdentity(accountId, accountGuid, accountName, provider);
    }
}
