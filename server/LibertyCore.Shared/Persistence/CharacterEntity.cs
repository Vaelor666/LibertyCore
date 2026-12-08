using Google.Protobuf;
using LibertyCore.Shared.Protocol;

namespace LibertyCore.Shared.Persistence;

/// <summary>
/// Persistent character record stored in PostgreSQL (or local JSON fallback when offline).
/// </summary>
public sealed class CharacterEntity
{
    /// <summary>
    /// 64-bit Gate character slot/enter identifier (PK; sent in GateEnterWorldRequest #1).
    /// </summary>
    public long CharacterId { get; set; }

    /// <summary>
    /// 64-bit internal character GUID observed in GateCharacterSummary (#10).
    /// </summary>
    public long CharacterGuid { get; set; }

    public string AccountId { get; set; } = string.Empty;

    public int WorldId { get; set; } = 10858;

    public int WorldCode { get; set; } = 84;

    public int SlotIndex { get; set; }

    public string Name { get; set; } = string.Empty;

    public int BodyType { get; set; } = 2;

    public byte[] AppearanceBlob { get; set; } = [];

    public int Level { get; set; } = 1;

    public long Experience { get; set; }

    public int CurrentHp { get; set; } = 5562;

    public int MaxHp { get; set; } = 5562;

    public int CurrentMp { get; set; } = 3000;

    public int MaxMp { get; set; } = 3000;

    public int ZoneId { get; set; } = 20202;

    public float PosX { get; set; } = -856133.625f;

    public float PosY { get; set; } = 630478.1875f;

    public float PosZ { get; set; } = -51117.01171875f;

    public int Yaw { get; set; } = 37864;

    public string GuildName { get; set; } = string.Empty;

    public string LastTransferTicket { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset LastPlayedAt { get; set; }

    public AccountEntity? Account { get; set; }

    public WorldServerEntity? WorldServer { get; set; }

    public ICollection<CharacterInventoryEntity> InventoryItems { get; set; } = [];

    public ICollection<CharacterEquipmentEntity> EquipmentItems { get; set; } = [];

    public ICollection<CharacterSkillEntity> Skills { get; set; } = [];

    /// <summary>
    /// Converts this persistent character entity into the wire GateCharacterSummary message.
    /// </summary>
    public GateCharacterSummary ToProto()
    {
        long createdSeconds = CreatedAt.ToUnixTimeSeconds();
        int createdNanos = (int)((CreatedAt.Ticks % TimeSpan.TicksPerSecond) * 100);
        long playedSeconds = LastPlayedAt.ToUnixTimeSeconds();
        int playedNanos = (int)((LastPlayedAt.Ticks % TimeSpan.TicksPerSecond) * 100);

        return new GateCharacterSummary
        {
            WorldId = WorldId,
            UnknownField2 = WorldCode,
            CharacterId = (ulong)CharacterId,
            CharacterName = Name,
            UnknownField5 = 1,
            UnknownField7 = BodyType,
            CharacterGuid = (ulong)CharacterGuid,
            CreatedAt = new GateTimestamp
            {
                Seconds = createdSeconds,
                Nanos = createdNanos
            },
            UpdatedAt = new GateTimestamp
            {
                Seconds = playedSeconds,
                Nanos = playedNanos
            },
            GuildName = GuildName,
            UnknownField14 = ByteString.Empty,
            UnknownField17 = BodyType,
            AppearanceBlob = ByteString.CopyFrom(AppearanceBlob),
            UnknownField19 = BodyType,
            UnknownField22 = ByteString.Empty,
            ZonePosition = new GateZonePosition
            {
                ZoneId = (uint)ZoneId,
                X = PosX,
                Y = PosY,
                Z = PosZ
            },
            UnknownField27 = ByteString.Empty
        };
    }
}
