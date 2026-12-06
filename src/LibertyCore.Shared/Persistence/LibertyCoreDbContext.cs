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

    public DbSet<ItemTemplateEntity> ItemTemplates => Set<ItemTemplateEntity>();

    public DbSet<SkillTemplateEntity> SkillTemplates => Set<SkillTemplateEntity>();

    public DbSet<SkillEffectEntity> SkillEffects => Set<SkillEffectEntity>();

    public DbSet<SkillSetEntity> SkillSets => Set<SkillSetEntity>();

    public DbSet<QuestTemplateEntity> QuestTemplates => Set<QuestTemplateEntity>();

    public DbSet<NpcTemplateEntity> NpcTemplates => Set<NpcTemplateEntity>();

    public DbSet<ZoneSafePointEntity> ZoneSafePoints => Set<ZoneSafePointEntity>();

    public DbSet<StaticNpcSpawnEntity> StaticNpcSpawns => Set<StaticNpcSpawnEntity>();

    public DbSet<LocalizationStringEntity> LocalizationStrings => Set<LocalizationStringEntity>();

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

        var itemTemplates = modelBuilder.Entity<ItemTemplateEntity>();
        itemTemplates.ToTable("item_templates");
        itemTemplates.HasKey(x => x.ItemId);
        itemTemplates.Property(x => x.ItemId).HasColumnName("item_id").ValueGeneratedNever();
        itemTemplates.Property(x => x.NameKey).HasColumnName("name_key").HasMaxLength(128).IsRequired();
        itemTemplates.Property(x => x.DisplayName).HasColumnName("display_name").HasMaxLength(256).IsRequired();
        itemTemplates.Property(x => x.Category).HasColumnName("category").HasMaxLength(64).IsRequired();
        itemTemplates.Property(x => x.EquipSlot).HasColumnName("equip_slot");
        itemTemplates.Property(x => x.ItemSlotIndex).HasColumnName("item_slot_index");
        itemTemplates.Property(x => x.WeaponType).HasColumnName("weapon_type").HasMaxLength(64).IsRequired();
        itemTemplates.Property(x => x.Grade).HasColumnName("grade").HasDefaultValue(0).IsRequired();
        itemTemplates.Property(x => x.RawPropertiesJson).HasColumnName("raw_properties_json").HasColumnType("jsonb").IsRequired();
        itemTemplates.HasIndex(x => x.NameKey).HasDatabaseName("ix_item_templates_name_key");
        itemTemplates.HasIndex(x => x.EquipSlot).HasDatabaseName("ix_item_templates_equip_slot");
        itemTemplates.HasIndex(x => x.Category).HasDatabaseName("ix_item_templates_category");

        var skillTemplates = modelBuilder.Entity<SkillTemplateEntity>();
        skillTemplates.ToTable("skill_templates");
        skillTemplates.HasKey(x => x.SkillId);
        skillTemplates.Property(x => x.SkillId).HasColumnName("skill_id").ValueGeneratedNever();
        skillTemplates.Property(x => x.NameKey).HasColumnName("name_key").HasMaxLength(128).IsRequired();
        skillTemplates.Property(x => x.DisplayName).HasColumnName("display_name").HasMaxLength(256).IsRequired();
        skillTemplates.Property(x => x.WeaponType).HasColumnName("weapon_type").HasMaxLength(64).IsRequired();
        skillTemplates.Property(x => x.SkillGroupId).HasColumnName("skill_group_id");
        skillTemplates.Property(x => x.DefaultVariantId).HasColumnName("default_variant_id").HasDefaultValue(1).IsRequired();
        skillTemplates.Property(x => x.CooldownMs).HasColumnName("cooldown_ms").HasDefaultValue(0).IsRequired();
        skillTemplates.Property(x => x.ManaCost).HasColumnName("mana_cost").HasDefaultValue(0).IsRequired();
        skillTemplates.Property(x => x.RangeCm).HasColumnName("range_cm").HasDefaultValue(0).IsRequired();
        skillTemplates.Property(x => x.RawPropertiesJson).HasColumnName("raw_properties_json").HasColumnType("jsonb").IsRequired();
        skillTemplates.HasIndex(x => x.NameKey).HasDatabaseName("ix_skill_templates_name_key");
        skillTemplates.HasIndex(x => x.WeaponType).HasDatabaseName("ix_skill_templates_weapon_type");

        var questTemplates = modelBuilder.Entity<QuestTemplateEntity>();
        questTemplates.ToTable("quest_templates");
        questTemplates.HasKey(x => x.QuestId);
        questTemplates.Property(x => x.QuestId).HasColumnName("quest_id").ValueGeneratedNever();
        questTemplates.Property(x => x.NameKey).HasColumnName("name_key").HasMaxLength(128).IsRequired();
        questTemplates.Property(x => x.DisplayName).HasColumnName("display_name").HasMaxLength(256).IsRequired();
        questTemplates.Property(x => x.Chapter).HasColumnName("chapter").HasMaxLength(128).IsRequired();
        questTemplates.Property(x => x.ObjectivesJson).HasColumnName("objectives_json").HasColumnType("jsonb").IsRequired();
        questTemplates.Property(x => x.RewardsJson).HasColumnName("rewards_json").HasColumnType("jsonb").IsRequired();
        questTemplates.HasIndex(x => x.NameKey).HasDatabaseName("ix_quest_templates_name_key");

        var npcTemplates = modelBuilder.Entity<NpcTemplateEntity>();
        npcTemplates.ToTable("npc_templates");
        npcTemplates.HasKey(x => x.NpcId);
        npcTemplates.Property(x => x.NpcId).HasColumnName("npc_id").ValueGeneratedNever();
        npcTemplates.Property(x => x.NameKey).HasColumnName("name_key").HasMaxLength(128).IsRequired();
        npcTemplates.Property(x => x.DisplayName).HasColumnName("display_name").HasMaxLength(256).IsRequired();
        npcTemplates.Property(x => x.Level).HasColumnName("level").HasDefaultValue(1).IsRequired();
        npcTemplates.Property(x => x.MaxHp).HasColumnName("max_hp").HasDefaultValue(1000).IsRequired();
        npcTemplates.Property(x => x.MoveSpeed).HasColumnName("move_speed").HasDefaultValue(400.0f).IsRequired();
        npcTemplates.Property(x => x.IsHostile).HasColumnName("is_hostile").HasDefaultValue(false).IsRequired();
        npcTemplates.Property(x => x.RawPropertiesJson).HasColumnName("raw_properties_json").HasColumnType("jsonb").IsRequired();
        npcTemplates.HasIndex(x => x.NameKey).HasDatabaseName("ix_npc_templates_name_key");

        var safePoints = modelBuilder.Entity<ZoneSafePointEntity>();
        safePoints.ToTable("zone_safe_points");
        safePoints.HasKey(x => x.Id);
        safePoints.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        safePoints.Property(x => x.ZoneId).HasColumnName("zone_id").IsRequired();
        safePoints.Property(x => x.Name).HasColumnName("name").HasMaxLength(128).IsRequired();
        safePoints.Property(x => x.PosX).HasColumnName("pos_x").IsRequired();
        safePoints.Property(x => x.PosY).HasColumnName("pos_y").IsRequired();
        safePoints.Property(x => x.PosZ).HasColumnName("pos_z").IsRequired();
        safePoints.Property(x => x.Yaw).HasColumnName("yaw").HasDefaultValue(0).IsRequired();
        safePoints.Property(x => x.IsDefaultSpawn).HasColumnName("is_default_spawn").HasDefaultValue(false).IsRequired();
        safePoints.HasIndex(x => new { x.ZoneId, x.IsDefaultSpawn }).HasDatabaseName("ix_zone_safe_points_zone_default");

        var staticNpcSpawns = modelBuilder.Entity<StaticNpcSpawnEntity>();
        staticNpcSpawns.ToTable("static_npc_spawns");
        staticNpcSpawns.HasKey(x => x.Id);
        staticNpcSpawns.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        staticNpcSpawns.Property(x => x.ZoneId).HasColumnName("zone_id").IsRequired();
        staticNpcSpawns.Property(x => x.NpcId).HasColumnName("npc_id").IsRequired();
        staticNpcSpawns.Property(x => x.PosX).HasColumnName("pos_x").IsRequired();
        staticNpcSpawns.Property(x => x.PosY).HasColumnName("pos_y").IsRequired();
        staticNpcSpawns.Property(x => x.PosZ).HasColumnName("pos_z").IsRequired();
        staticNpcSpawns.Property(x => x.Yaw).HasColumnName("yaw").HasDefaultValue(0).IsRequired();
        staticNpcSpawns.HasIndex(x => x.ZoneId).HasDatabaseName("ix_static_npc_spawns_zone_id");
        staticNpcSpawns.HasIndex(x => x.NpcId).HasDatabaseName("ix_static_npc_spawns_npc_id");

        var skillEffects = modelBuilder.Entity<SkillEffectEntity>();
        skillEffects.ToTable("skill_effects");
        skillEffects.HasKey(x => x.Id);
        skillEffects.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        skillEffects.Property(x => x.SkillId).HasColumnName("skill_id").IsRequired();
        skillEffects.Property(x => x.EffectType).HasColumnName("effect_type").HasMaxLength(32).IsRequired();
        skillEffects.Property(x => x.TargetType).HasColumnName("target_type").HasMaxLength(32).IsRequired();
        skillEffects.Property(x => x.DamageMultiplier).HasColumnName("damage_multiplier").HasDefaultValue(1.0f).IsRequired();
        skillEffects.Property(x => x.DashDistanceCm).HasColumnName("dash_distance_cm").HasDefaultValue(0).IsRequired();
        skillEffects.Property(x => x.StopOffsetCm).HasColumnName("stop_offset_cm").HasDefaultValue(180).IsRequired();
        skillEffects.Property(x => x.MpCost).HasColumnName("mp_cost").HasDefaultValue(0).IsRequired();
        skillEffects.Property(x => x.StaminaCost).HasColumnName("stamina_cost").HasDefaultValue(0).IsRequired();
        skillEffects.Property(x => x.CooldownMs).HasColumnName("cooldown_ms").HasDefaultValue(1000).IsRequired();
        skillEffects.Property(x => x.CastTimeMs).HasColumnName("cast_time_ms").HasDefaultValue(0).IsRequired();
        skillEffects.Property(x => x.GlobalCooldownMs).HasColumnName("global_cooldown_ms").HasDefaultValue(400).IsRequired();
        skillEffects.Property(x => x.MinRangeCm).HasColumnName("min_range_cm").HasDefaultValue(0).IsRequired();
        skillEffects.Property(x => x.MaxRangeCm).HasColumnName("max_range_cm").HasDefaultValue(350).IsRequired();
        skillEffects.Property(x => x.RawPropertiesJson).HasColumnName("raw_properties_json").HasColumnType("jsonb").IsRequired();
        skillEffects.HasIndex(x => x.SkillId).HasDatabaseName("ix_skill_effects_skill_id");
        skillEffects.HasIndex(x => x.EffectType).HasDatabaseName("ix_skill_effects_effect_type");

        var skillSets = modelBuilder.Entity<SkillSetEntity>();
        skillSets.ToTable("skill_sets");
        skillSets.HasKey(x => x.Id);
        skillSets.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        skillSets.Property(x => x.SkillSetGuid).HasColumnName("skill_set_guid").IsRequired();
        skillSets.Property(x => x.SkillSetId).HasColumnName("skill_set_id").HasMaxLength(128).IsRequired();
        skillSets.Property(x => x.WeaponCategory).HasColumnName("weapon_category").HasMaxLength(64).IsRequired();
        skillSets.Property(x => x.DefenseComplexGuid).HasColumnName("defense_complex_guid").HasDefaultValue(0).IsRequired();
        skillSets.Property(x => x.ComplexGuid).HasColumnName("complex_guid").IsRequired();
        skillSets.Property(x => x.WireSkillHash).HasColumnName("wire_skill_hash").IsRequired();
        skillSets.Property(x => x.SkillIdKey).HasColumnName("skill_id_key").HasMaxLength(128).IsRequired();
        skillSets.Property(x => x.IsBasicAttack).HasColumnName("is_basic_attack").HasDefaultValue(false).IsRequired();
        skillSets.Property(x => x.ComboStep).HasColumnName("combo_step").HasDefaultValue(0).IsRequired();
        skillSets.Property(x => x.NextSkillId).HasColumnName("next_skill_id").HasMaxLength(128).IsRequired();
        skillSets.Property(x => x.SlotAffinity).HasColumnName("slot_affinity").HasMaxLength(64).IsRequired();
        skillSets.Property(x => x.UnlockLevel).HasColumnName("unlock_level").HasDefaultValue(1).IsRequired();
        skillSets.HasIndex(x => x.ComplexGuid).HasDatabaseName("ix_skill_sets_complex_guid");
        skillSets.HasIndex(x => x.WireSkillHash).HasDatabaseName("ix_skill_sets_wire_skill_hash");
        skillSets.HasIndex(x => x.WeaponCategory).HasDatabaseName("ix_skill_sets_weapon_category");

        var localizationStrings = modelBuilder.Entity<LocalizationStringEntity>();
        localizationStrings.ToTable("localization_strings");
        localizationStrings.HasKey(x => x.StringKey);
        localizationStrings.Property(x => x.StringKey).HasColumnName("string_key").HasMaxLength(192).IsRequired();
        localizationStrings.Property(x => x.EnText).HasColumnName("en_text").IsRequired();
    }
}
