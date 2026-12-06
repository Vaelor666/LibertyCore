namespace LibertyCore.Shared.Persistence;

/// <summary>
/// Static safe-place / resurrection / spawn point stored in zone_safe_points.
/// </summary>
public sealed class ZoneSafePointEntity
{
    public int Id { get; set; }

    public int ZoneId { get; set; }

    public string Name { get; set; } = string.Empty;

    public float PosX { get; set; }

    public float PosY { get; set; }

    public float PosZ { get; set; }

    public int Yaw { get; set; }

    public bool IsDefaultSpawn { get; set; }
}
