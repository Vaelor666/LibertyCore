namespace LibertyCore.Shared.Persistence;

/// <summary>
/// Persistent world/realm directory record stored in the PostgreSQL world_servers table.
/// </summary>
public sealed class WorldServerEntity
{
    public int WorldId { get; set; }

    public int WorldCode { get; set; }

    public string RegionCode { get; set; } = "AS";

    public string Name { get; set; } = "LibertyCore Local";

    public string GatewayHost { get; set; } = "127.0.0.1";

    public int GatewayPort { get; set; } = 10000;

    public int WorldPort { get; set; } = 11000;

    public string Status { get; set; } = "Good";

    public int Population { get; set; }

    public ICollection<CharacterEntity> Characters { get; set; } = [];
}
