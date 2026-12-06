namespace LibertyCore.Shared.Persistence;

/// <summary>
/// Persistent account record stored in the PostgreSQL accounts table.
/// </summary>
public sealed class AccountEntity
{
    public string AccountId { get; set; } = string.Empty;

    public Guid AccountGuid { get; set; }

    public string Username { get; set; } = string.Empty;

    public string? SteamId { get; set; }

    public string AuthProvider { get; set; } = "local";

    public string? SessionToken { get; set; }

    public DateTimeOffset? SessionExpiresAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset LastLoginAt { get; set; }

    public ICollection<CharacterEntity> Characters { get; set; } = [];
}
