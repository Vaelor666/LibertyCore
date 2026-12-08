namespace LibertyCore.Shared.Persistence;

/// <summary>
/// Static world NPC placement coordinate stored in static_npc_spawns.
/// </summary>
public sealed class StaticNpcSpawnEntity
{
    public long Id { get; set; }

    public int ZoneId { get; set; }

    public int NpcId { get; set; }

    public float PosX { get; set; }

    public float PosY { get; set; }

    public float PosZ { get; set; }

    public int Yaw { get; set; }
}
