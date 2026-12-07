using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace LibertyCore.Shared.Persistence;

/// <summary>
/// EF Core PostgreSQL database context for LibertyCore accounts, worlds, characters, inventory, and equipment.
/// </summary>
public sealed class LibertyCoreDbContext(DbContextOptions<LibertyCoreDbContext> options) : DbContext(options)
{
    public const int DefaultWorldId = 10858;
    public const int DefaultWorldCode = 84;

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        optionsBuilder.ConfigureWarnings(w => w.Ignore(RelationalEventId.PendingModelChangesWarning));
    }

    public DbSet<AccountEntity> Accounts => Set<AccountEntity>();

    public DbSet<WorldServerEntity> WorldServers => Set<WorldServerEntity>();

    public DbSet<CharacterEntity> Characters => Set<CharacterEntity>();

    public DbSet<CharacterInventoryEntity> CharacterInventory => Set<CharacterInventoryEntity>();

    public DbSet<CharacterEquipmentEntity> CharacterEquipment => Set<CharacterEquipmentEntity>();

    public DbSet<CharacterSkillEntity> CharacterSkills => Set<CharacterSkillEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var accounts = modelBuilder.Entity<AccountEntity>();
        accounts.ToTable("accounts");
        accounts.HasKey(x => x.AccountId);
        accounts.Property(x => x.AccountId).HasColumnName("account_id").HasMaxLength(128).IsRequired();
        accounts.Property(x => x.AccountGuid).HasColumnName("account_guid").IsRequired();
        accounts.Property(x => x.Username).HasColumnName("username").HasMaxLength(128).IsRequired();
        accounts.Property(x => x.SteamId).HasColumnName("steam_id").HasMaxLength(64);
        accounts.Property(x => x.AuthProvider).HasColumnName("auth_provider").HasMaxLength(32).IsRequired();
        accounts.Property(x => x.SessionToken).HasColumnName("session_token").HasMaxLength(256);
        accounts.Property(x => x.SessionExpiresAt).HasColumnName("session_expires_at");
        accounts.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired();
        accounts.Property(x => x.LastLoginAt).HasColumnName("last_login_at").IsRequired();
        accounts.HasIndex(x => x.AccountGuid).IsUnique().HasDatabaseName("ix_accounts_account_guid");

        var worlds = modelBuilder.Entity<WorldServerEntity>();
        worlds.ToTable("world_servers");
        worlds.HasKey(x => x.WorldId);
        worlds.Property(x => x.WorldId).HasColumnName("world_id").ValueGeneratedNever();
        worlds.Property(x => x.WorldCode).HasColumnName("world_code").IsRequired();
        worlds.Property(x => x.RegionCode).HasColumnName("region_code").HasMaxLength(16).IsRequired();
        worlds.Property(x => x.Name).HasColumnName("name").HasMaxLength(64).IsRequired();
        worlds.Property(x => x.GatewayHost).HasColumnName("gateway_host").HasMaxLength(64).IsRequired();
        worlds.Property(x => x.GatewayPort).HasColumnName("gateway_port").IsRequired();
        worlds.Property(x => x.WorldPort).HasColumnName("world_port").IsRequired();
        worlds.Property(x => x.Status).HasColumnName("status").HasMaxLength(32).IsRequired();
        worlds.Property(x => x.Population).HasColumnName("population").IsRequired();
        worlds.HasIndex(x => x.WorldCode).IsUnique().HasDatabaseName("ix_world_servers_world_code");
        worlds.HasData(new WorldServerEntity
        {
            WorldId = DefaultWorldId,
            WorldCode = DefaultWorldCode,
            RegionCode = "AS",
            Name = "LibertyCore Local",
            GatewayHost = "127.0.0.1",
            GatewayPort = 10000,
            WorldPort = 11000,
            Status = "Good",
            Population = 0
        });

        var characters = modelBuilder.Entity<CharacterEntity>();
        characters.ToTable("characters");
        characters.HasKey(x => x.CharacterId);
        characters.Property(x => x.CharacterId).HasColumnName("character_id").ValueGeneratedNever();
        characters.Property(x => x.CharacterGuid).HasColumnName("character_guid").IsRequired();
        characters.Property(x => x.AccountId).HasColumnName("account_id").HasMaxLength(128).IsRequired();
        characters.Property(x => x.WorldId).HasColumnName("world_id").IsRequired();
        characters.Property(x => x.WorldCode).HasColumnName("world_code").IsRequired();
        characters.Property(x => x.SlotIndex).HasColumnName("slot_index").IsRequired();
        characters.Property(x => x.Name).HasColumnName("name").HasMaxLength(64).IsRequired();
        characters.Property(x => x.BodyType).HasColumnName("body_type").IsRequired();
        characters.Property(x => x.AppearanceBlob).HasColumnName("appearance_blob").IsRequired();
        characters.Property(x => x.Level).HasColumnName("level").IsRequired();
        characters.Property(x => x.Experience).HasColumnName("experience").IsRequired();
        characters.Property(x => x.CurrentHp).HasColumnName("current_hp").HasDefaultValue(5562).IsRequired();
        characters.Property(x => x.MaxHp).HasColumnName("max_hp").HasDefaultValue(5562).IsRequired();
        characters.Property(x => x.CurrentMp).HasColumnName("current_mp").HasDefaultValue(3000).IsRequired();
        characters.Property(x => x.MaxMp).HasColumnName("max_mp").HasDefaultValue(3000).IsRequired();
        characters.Property(x => x.ZoneId).HasColumnName("zone_id").IsRequired();
        characters.Property(x => x.PosX).HasColumnName("pos_x").IsRequired();
        characters.Property(x => x.PosY).HasColumnName("pos_y").IsRequired();
        characters.Property(x => x.PosZ).HasColumnName("pos_z").IsRequired();
        characters.Property(x => x.Yaw).HasColumnName("yaw").IsRequired();
        characters.Property(x => x.GuildName).HasColumnName("guild_name").HasMaxLength(64).IsRequired();
        characters.Property(x => x.LastTransferTicket).HasColumnName("last_transfer_ticket").HasMaxLength(64).IsRequired();
        characters.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired();
        characters.Property(x => x.LastPlayedAt).HasColumnName("last_played_at").IsRequired();

        characters.HasIndex(x => x.CharacterGuid).IsUnique().HasDatabaseName("ix_characters_character_guid");
        characters.HasIndex(x => new { x.AccountId, x.WorldId, x.SlotIndex })
            .IsUnique()
            .HasDatabaseName("ix_characters_account_world_slot");
        characters.HasIndex(x => x.Name)
            .IsUnique()
            .HasDatabaseName("ix_characters_name");

        characters.HasOne(x => x.Account)
            .WithMany(a => a.Characters)
            .HasForeignKey(x => x.AccountId)
            .OnDelete(DeleteBehavior.Cascade);

        characters.HasOne(x => x.WorldServer)
            .WithMany(w => w.Characters)
            .HasForeignKey(x => x.WorldId)
            .OnDelete(DeleteBehavior.Restrict);

        var inventory = modelBuilder.Entity<CharacterInventoryEntity>();
        inventory.ToTable("character_inventory");
        inventory.HasKey(x => x.Id);
        inventory.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        inventory.Property(x => x.CharacterId).HasColumnName("character_id").IsRequired();
        inventory.Property(x => x.BagSlot).HasColumnName("bag_slot").IsRequired();
        inventory.Property(x => x.ItemTemplateId).HasColumnName("item_template_id").IsRequired();
        inventory.Property(x => x.Quantity).HasColumnName("quantity").IsRequired();
        inventory.Property(x => x.ItemGuid).HasColumnName("item_guid").IsRequired();
        inventory.Property(x => x.AcquiredAt).HasColumnName("acquired_at").IsRequired();
        inventory.HasIndex(x => new { x.CharacterId, x.BagSlot })
            .IsUnique()
            .HasDatabaseName("ix_character_inventory_char_slot");
        inventory.HasOne(x => x.Character)
            .WithMany(c => c.InventoryItems)
            .HasForeignKey(x => x.CharacterId)
            .OnDelete(DeleteBehavior.Cascade);

        var equipment = modelBuilder.Entity<CharacterEquipmentEntity>();
        equipment.ToTable("character_equipment");
        equipment.HasKey(x => x.Id);
        equipment.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        equipment.Property(x => x.CharacterId).HasColumnName("character_id").IsRequired();
        equipment.Property(x => x.EquipSlot).HasColumnName("equip_slot").IsRequired();
        equipment.Property(x => x.ItemTemplateId).HasColumnName("item_template_id").IsRequired();
        equipment.Property(x => x.ItemGuid).HasColumnName("item_guid").IsRequired();
        equipment.Property(x => x.EnhancementLevel).HasColumnName("enhancement_level").IsRequired();
        equipment.HasIndex(x => new { x.CharacterId, x.EquipSlot })
            .IsUnique()
            .HasDatabaseName("ix_character_equipment_char_slot");
        equipment.HasOne(x => x.Character)
            .WithMany(c => c.EquipmentItems)
            .HasForeignKey(x => x.CharacterId)
            .OnDelete(DeleteBehavior.Cascade);

        var skills = modelBuilder.Entity<CharacterSkillEntity>();
        skills.ToTable("character_skills");
        skills.HasKey(x => x.Id);
        skills.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        skills.Property(x => x.CharacterId).HasColumnName("character_id").IsRequired();
        skills.Property(x => x.SkillId).HasColumnName("skill_id").IsRequired();
        skills.Property(x => x.SkillLevel).HasColumnName("skill_level").IsRequired();
        skills.Property(x => x.EquippedVariantId).HasColumnName("equipped_variant_id").HasDefaultValue(1).IsRequired();
        skills.Property(x => x.SlotIndex).HasColumnName("slot_index").HasDefaultValue(-1).IsRequired();
        skills.Property(x => x.Flags).HasColumnName("flags").HasDefaultValue(0).IsRequired();
        skills.HasIndex(x => new { x.CharacterId, x.SkillId })
            .IsUnique()
            .HasDatabaseName("ix_character_skills_char_skill");
        skills.HasOne(x => x.Character)
            .WithMany(c => c.Skills)
            .HasForeignKey(x => x.CharacterId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
