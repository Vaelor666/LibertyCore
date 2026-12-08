using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace LibertyCore.Shared.Persistence.Migrations;

[DbContext(typeof(LibertyCoreDbContext))]
partial class LibertyCoreDbContextModelSnapshot : ModelSnapshot
{
    protected override void BuildModel(ModelBuilder modelBuilder)
    {
        modelBuilder
            .HasAnnotation("ProductVersion", "9.0.4")
            .HasAnnotation("Relational:MaxIdentifierLength", 63);

        NpgsqlModelBuilderExtensions.UseIdentityByDefaultColumns(modelBuilder);

        modelBuilder.Entity("LibertyCore.Shared.Persistence.AccountEntity", b =>
        {
            b.Property<string>("AccountId").HasMaxLength(128).HasColumnType("character varying(128)").HasColumnName("account_id");
            b.Property<Guid>("AccountGuid").HasColumnType("uuid").HasColumnName("account_guid");
            b.Property<string>("AuthProvider").IsRequired().HasMaxLength(32).HasColumnType("character varying(32)").HasColumnName("auth_provider");
            b.Property<DateTimeOffset>("CreatedAt").HasColumnType("timestamp with time zone").HasColumnName("created_at");
            b.Property<DateTimeOffset>("LastLoginAt").HasColumnType("timestamp with time zone").HasColumnName("last_login_at");
            b.Property<DateTimeOffset?>("SessionExpiresAt").HasColumnType("timestamp with time zone").HasColumnName("session_expires_at");
            b.Property<string>("SessionToken").HasMaxLength(256).HasColumnType("character varying(256)").HasColumnName("session_token");
            b.Property<string>("SteamId").HasMaxLength(64).HasColumnType("character varying(64)").HasColumnName("steam_id");
            b.Property<string>("Username").IsRequired().HasMaxLength(128).HasColumnType("character varying(128)").HasColumnName("username");

            b.HasKey("AccountId");
            b.HasIndex("AccountGuid").IsUnique().HasDatabaseName("ix_accounts_account_guid");
            b.ToTable("accounts");
        });

        modelBuilder.Entity("LibertyCore.Shared.Persistence.WorldServerEntity", b =>
        {
            b.Property<int>("WorldId").HasColumnType("integer").HasColumnName("world_id");
            b.Property<string>("GatewayHost").IsRequired().HasMaxLength(64).HasColumnType("character varying(64)").HasColumnName("gateway_host");
            b.Property<int>("GatewayPort").HasColumnType("integer").HasColumnName("gateway_port");
            b.Property<string>("Name").IsRequired().HasMaxLength(64).HasColumnType("character varying(64)").HasColumnName("name");
            b.Property<int>("Population").HasColumnType("integer").HasColumnName("population");
            b.Property<string>("RegionCode").IsRequired().HasMaxLength(16).HasColumnType("character varying(16)").HasColumnName("region_code");
            b.Property<string>("Status").IsRequired().HasMaxLength(32).HasColumnType("character varying(32)").HasColumnName("status");
            b.Property<int>("WorldCode").HasColumnType("integer").HasColumnName("world_code");
            b.Property<int>("WorldPort").HasColumnType("integer").HasColumnName("world_port");

            b.HasKey("WorldId");
            b.HasIndex("WorldCode").IsUnique().HasDatabaseName("ix_world_servers_world_code");
            b.ToTable("world_servers");

            b.HasData(new
            {
                WorldId = 10858,
                GatewayHost = "127.0.0.1",
                GatewayPort = 10000,
                Name = "LibertyCore Local",
                Population = 0,
                RegionCode = "AS",
                Status = "Good",
                WorldCode = 84,
                WorldPort = 11000
            });
        });

        modelBuilder.Entity("LibertyCore.Shared.Persistence.CharacterEntity", b =>
        {
            b.Property<long>("CharacterId").HasColumnType("bigint").HasColumnName("character_id");
            b.Property<string>("AccountId").IsRequired().HasMaxLength(128).HasColumnType("character varying(128)").HasColumnName("account_id");
            b.Property<byte[]>("AppearanceBlob").IsRequired().HasColumnType("bytea").HasColumnName("appearance_blob");
            b.Property<int>("BodyType").HasColumnType("integer").HasColumnName("body_type");
            b.Property<long>("CharacterGuid").HasColumnType("bigint").HasColumnName("character_guid");
            b.Property<DateTimeOffset>("CreatedAt").HasColumnType("timestamp with time zone").HasColumnName("created_at");
            b.Property<int>("CurrentHp").ValueGeneratedOnAdd().HasDefaultValue(5562).HasColumnType("integer").HasColumnName("current_hp");
            b.Property<int>("CurrentMp").ValueGeneratedOnAdd().HasDefaultValue(3000).HasColumnType("integer").HasColumnName("current_mp");
            b.Property<long>("Experience").HasColumnType("bigint").HasColumnName("experience");
            b.Property<string>("GuildName").IsRequired().HasMaxLength(64).HasColumnType("character varying(64)").HasColumnName("guild_name");
            b.Property<DateTimeOffset>("LastPlayedAt").HasColumnType("timestamp with time zone").HasColumnName("last_played_at");
            b.Property<string>("LastTransferTicket").IsRequired().HasMaxLength(64).HasColumnType("character varying(64)").HasColumnName("last_transfer_ticket");
            b.Property<int>("Level").HasColumnType("integer").HasColumnName("level");
            b.Property<int>("MaxHp").ValueGeneratedOnAdd().HasDefaultValue(5562).HasColumnType("integer").HasColumnName("max_hp");
            b.Property<int>("MaxMp").ValueGeneratedOnAdd().HasDefaultValue(3000).HasColumnType("integer").HasColumnName("max_mp");
            b.Property<string>("Name").IsRequired().HasMaxLength(64).HasColumnType("character varying(64)").HasColumnName("name");
            b.Property<float>("PosX").HasColumnType("real").HasColumnName("pos_x");
            b.Property<float>("PosY").HasColumnType("real").HasColumnName("pos_y");
            b.Property<float>("PosZ").HasColumnType("real").HasColumnName("pos_z");
            b.Property<int>("SlotIndex").HasColumnType("integer").HasColumnName("slot_index");
            b.Property<int>("WorldCode").HasColumnType("integer").HasColumnName("world_code");
            b.Property<int>("WorldId").HasColumnType("integer").HasColumnName("world_id");
            b.Property<int>("Yaw").HasColumnType("integer").HasColumnName("yaw");
            b.Property<int>("ZoneId").HasColumnType("integer").HasColumnName("zone_id");

            b.HasKey("CharacterId");
            b.HasIndex("CharacterGuid").IsUnique().HasDatabaseName("ix_characters_character_guid");
            b.HasIndex("Name").IsUnique().HasDatabaseName("ix_characters_name");
            b.HasIndex("WorldId");
            b.HasIndex("AccountId", "WorldId", "SlotIndex").IsUnique().HasDatabaseName("ix_characters_account_world_slot");
            b.ToTable("characters");
        });

        modelBuilder.Entity("LibertyCore.Shared.Persistence.CharacterInventoryEntity", b =>
        {
            b.Property<long>("Id").ValueGeneratedOnAdd().HasColumnType("bigint").HasColumnName("id");
            NpgsqlPropertyBuilderExtensions.UseIdentityByDefaultColumn(b.Property<long>("Id"));
            b.Property<DateTimeOffset>("AcquiredAt").HasColumnType("timestamp with time zone").HasColumnName("acquired_at");
            b.Property<int>("BagSlot").HasColumnType("integer").HasColumnName("bag_slot");
            b.Property<long>("CharacterId").HasColumnType("bigint").HasColumnName("character_id");
            b.Property<long>("ItemGuid").HasColumnType("bigint").HasColumnName("item_guid");
            b.Property<int>("ItemTemplateId").HasColumnType("integer").HasColumnName("item_template_id");
            b.Property<int>("Quantity").HasColumnType("integer").HasColumnName("quantity");

            b.HasKey("Id");
            b.HasIndex("CharacterId", "BagSlot").IsUnique().HasDatabaseName("ix_character_inventory_char_slot");
            b.ToTable("character_inventory");
        });

        modelBuilder.Entity("LibertyCore.Shared.Persistence.CharacterEquipmentEntity", b =>
        {
            b.Property<long>("Id").ValueGeneratedOnAdd().HasColumnType("bigint").HasColumnName("id");
            NpgsqlPropertyBuilderExtensions.UseIdentityByDefaultColumn(b.Property<long>("Id"));
            b.Property<long>("CharacterId").HasColumnType("bigint").HasColumnName("character_id");
            b.Property<int>("EnhancementLevel").HasColumnType("integer").HasColumnName("enhancement_level");
            b.Property<int>("EquipSlot").HasColumnType("integer").HasColumnName("equip_slot");
            b.Property<long>("ItemGuid").HasColumnType("bigint").HasColumnName("item_guid");
            b.Property<int>("ItemTemplateId").HasColumnType("integer").HasColumnName("item_template_id");

            b.HasKey("Id");
            b.HasIndex("CharacterId", "EquipSlot").IsUnique().HasDatabaseName("ix_character_equipment_char_slot");
            b.ToTable("character_equipment");
        });

        modelBuilder.Entity("LibertyCore.Shared.Persistence.CharacterSkillEntity", b =>
        {
            b.Property<long>("Id").ValueGeneratedOnAdd().HasColumnType("bigint").HasColumnName("id");
            NpgsqlPropertyBuilderExtensions.UseIdentityByDefaultColumn(b.Property<long>("Id"));
            b.Property<long>("CharacterId").HasColumnType("bigint").HasColumnName("character_id");
            b.Property<int>("EquippedVariantId").ValueGeneratedOnAdd().HasDefaultValue(1).HasColumnType("integer").HasColumnName("equipped_variant_id");
            b.Property<int>("Flags").ValueGeneratedOnAdd().HasDefaultValue(0).HasColumnType("integer").HasColumnName("flags");
            b.Property<int>("SkillId").HasColumnType("integer").HasColumnName("skill_id");
            b.Property<int>("SkillLevel").HasColumnType("integer").HasColumnName("skill_level");
            b.Property<int>("SlotIndex").ValueGeneratedOnAdd().HasDefaultValue(-1).HasColumnType("integer").HasColumnName("slot_index");

            b.HasKey("Id");
            b.HasIndex("CharacterId", "SkillId").IsUnique().HasDatabaseName("ix_character_skills_char_skill");
            b.ToTable("character_skills");
        });

        modelBuilder.Entity("LibertyCore.Shared.Persistence.CharacterEntity", b =>
        {
            b.HasOne("LibertyCore.Shared.Persistence.AccountEntity", "Account")
                .WithMany("Characters")
                .HasForeignKey("AccountId")
                .OnDelete(DeleteBehavior.Cascade)
                .IsRequired();

            b.HasOne("LibertyCore.Shared.Persistence.WorldServerEntity", "WorldServer")
                .WithMany("Characters")
                .HasForeignKey("WorldId")
                .OnDelete(DeleteBehavior.Restrict)
                .IsRequired();

            b.Navigation("Account");
            b.Navigation("WorldServer");
        });

        modelBuilder.Entity("LibertyCore.Shared.Persistence.CharacterInventoryEntity", b =>
        {
            b.HasOne("LibertyCore.Shared.Persistence.CharacterEntity", "Character")
                .WithMany("InventoryItems")
                .HasForeignKey("CharacterId")
                .OnDelete(DeleteBehavior.Cascade)
                .IsRequired();

            b.Navigation("Character");
        });

        modelBuilder.Entity("LibertyCore.Shared.Persistence.CharacterEquipmentEntity", b =>
        {
            b.HasOne("LibertyCore.Shared.Persistence.CharacterEntity", "Character")
                .WithMany("EquipmentItems")
                .HasForeignKey("CharacterId")
                .OnDelete(DeleteBehavior.Cascade)
                .IsRequired();

            b.Navigation("Character");
        });

        modelBuilder.Entity("LibertyCore.Shared.Persistence.CharacterSkillEntity", b =>
        {
            b.HasOne("LibertyCore.Shared.Persistence.CharacterEntity", "Character")
                .WithMany("Skills")
                .HasForeignKey("CharacterId")
                .OnDelete(DeleteBehavior.Cascade)
                .IsRequired();

            b.Navigation("Character");
        });

        modelBuilder.Entity("LibertyCore.Shared.Persistence.ItemTemplateEntity", b =>
        {
            b.Property<int>("ItemId").HasColumnType("integer").HasColumnName("item_id");
            b.Property<string>("Category").IsRequired().HasMaxLength(64).HasColumnType("character varying(64)").HasColumnName("category");
            b.Property<string>("DisplayName").IsRequired().HasMaxLength(256).HasColumnType("character varying(256)").HasColumnName("display_name");
            b.Property<int?>("EquipSlot").HasColumnType("integer").HasColumnName("equip_slot");
            b.Property<int>("Grade").ValueGeneratedOnAdd().HasColumnType("integer").HasDefaultValue(0).HasColumnName("grade");
            b.Property<int?>("ItemSlotIndex").HasColumnType("integer").HasColumnName("item_slot_index");
            b.Property<string>("NameKey").IsRequired().HasMaxLength(128).HasColumnType("character varying(128)").HasColumnName("name_key");
            b.Property<string>("RawPropertiesJson").IsRequired().HasColumnType("jsonb").HasColumnName("raw_properties_json");
            b.Property<string>("WeaponType").IsRequired().HasMaxLength(64).HasColumnType("character varying(64)").HasColumnName("weapon_type");

            b.HasKey("ItemId");
            b.HasIndex("Category").HasDatabaseName("ix_item_templates_category");
            b.HasIndex("EquipSlot").HasDatabaseName("ix_item_templates_equip_slot");
            b.HasIndex("NameKey").HasDatabaseName("ix_item_templates_name_key");
            b.ToTable("item_templates");
        });

        modelBuilder.Entity("LibertyCore.Shared.Persistence.SkillTemplateEntity", b =>
        {
            b.Property<int>("SkillId").HasColumnType("integer").HasColumnName("skill_id");
            b.Property<int>("CooldownMs").ValueGeneratedOnAdd().HasColumnType("integer").HasDefaultValue(0).HasColumnName("cooldown_ms");
            b.Property<int>("DefaultVariantId").ValueGeneratedOnAdd().HasColumnType("integer").HasDefaultValue(1).HasColumnName("default_variant_id");
            b.Property<string>("DisplayName").IsRequired().HasMaxLength(256).HasColumnType("character varying(256)").HasColumnName("display_name");
            b.Property<int>("ManaCost").ValueGeneratedOnAdd().HasColumnType("integer").HasDefaultValue(0).HasColumnName("mana_cost");
            b.Property<string>("NameKey").IsRequired().HasMaxLength(128).HasColumnType("character varying(128)").HasColumnName("name_key");
            b.Property<int>("RangeCm").ValueGeneratedOnAdd().HasColumnType("integer").HasDefaultValue(0).HasColumnName("range_cm");
            b.Property<string>("RawPropertiesJson").IsRequired().HasColumnType("jsonb").HasColumnName("raw_properties_json");
            b.Property<int?>("SkillGroupId").HasColumnType("integer").HasColumnName("skill_group_id");
            b.Property<string>("WeaponType").IsRequired().HasMaxLength(64).HasColumnType("character varying(64)").HasColumnName("weapon_type");

            b.HasKey("SkillId");
            b.HasIndex("NameKey").HasDatabaseName("ix_skill_templates_name_key");
            b.HasIndex("WeaponType").HasDatabaseName("ix_skill_templates_weapon_type");
            b.ToTable("skill_templates");
        });

        modelBuilder.Entity("LibertyCore.Shared.Persistence.QuestTemplateEntity", b =>
        {
            b.Property<int>("QuestId").HasColumnType("integer").HasColumnName("quest_id");
            b.Property<string>("Chapter").IsRequired().HasMaxLength(128).HasColumnType("character varying(128)").HasColumnName("chapter");
            b.Property<string>("DisplayName").IsRequired().HasMaxLength(256).HasColumnType("character varying(256)").HasColumnName("display_name");
            b.Property<string>("NameKey").IsRequired().HasMaxLength(128).HasColumnType("character varying(128)").HasColumnName("name_key");
            b.Property<string>("ObjectivesJson").IsRequired().HasColumnType("jsonb").HasColumnName("objectives_json");
            b.Property<string>("RewardsJson").IsRequired().HasColumnType("jsonb").HasColumnName("rewards_json");

            b.HasKey("QuestId");
            b.HasIndex("NameKey").HasDatabaseName("ix_quest_templates_name_key");
            b.ToTable("quest_templates");
        });

        modelBuilder.Entity("LibertyCore.Shared.Persistence.NpcTemplateEntity", b =>
        {
            b.Property<int>("NpcId").HasColumnType("integer").HasColumnName("npc_id");
            b.Property<string>("DisplayName").IsRequired().HasMaxLength(256).HasColumnType("character varying(256)").HasColumnName("display_name");
            b.Property<bool>("IsHostile").ValueGeneratedOnAdd().HasColumnType("boolean").HasDefaultValue(false).HasColumnName("is_hostile");
            b.Property<int>("Level").ValueGeneratedOnAdd().HasColumnType("integer").HasDefaultValue(1).HasColumnName("level");
            b.Property<int>("MaxHp").ValueGeneratedOnAdd().HasColumnType("integer").HasDefaultValue(1000).HasColumnName("max_hp");
            b.Property<float>("MoveSpeed").ValueGeneratedOnAdd().HasColumnType("real").HasDefaultValue(400.0f).HasColumnName("move_speed");
            b.Property<string>("NameKey").IsRequired().HasMaxLength(128).HasColumnType("character varying(128)").HasColumnName("name_key");
            b.Property<string>("RawPropertiesJson").IsRequired().HasColumnType("jsonb").HasColumnName("raw_properties_json");

            b.HasKey("NpcId");
            b.HasIndex("NameKey").HasDatabaseName("ix_npc_templates_name_key");
            b.ToTable("npc_templates");
        });

        modelBuilder.Entity("LibertyCore.Shared.Persistence.ZoneSafePointEntity", b =>
        {
            b.Property<int>("Id").HasColumnType("integer").HasColumnName("id");
            b.Property<bool>("IsDefaultSpawn").ValueGeneratedOnAdd().HasColumnType("boolean").HasDefaultValue(false).HasColumnName("is_default_spawn");
            b.Property<string>("Name").IsRequired().HasMaxLength(128).HasColumnType("character varying(128)").HasColumnName("name");
            b.Property<float>("PosX").HasColumnType("real").HasColumnName("pos_x");
            b.Property<float>("PosY").HasColumnType("real").HasColumnName("pos_y");
            b.Property<float>("PosZ").HasColumnType("real").HasColumnName("pos_z");
            b.Property<int>("Yaw").ValueGeneratedOnAdd().HasColumnType("integer").HasDefaultValue(0).HasColumnName("yaw");
            b.Property<int>("ZoneId").HasColumnType("integer").HasColumnName("zone_id");

            b.HasKey("Id");
            b.HasIndex("ZoneId", "IsDefaultSpawn").HasDatabaseName("ix_zone_safe_points_zone_default");
            b.ToTable("zone_safe_points");
        });

        modelBuilder.Entity("LibertyCore.Shared.Persistence.StaticNpcSpawnEntity", b =>
        {
            b.Property<long>("Id").HasColumnType("bigint").HasColumnName("id");
            b.Property<int>("NpcId").HasColumnType("integer").HasColumnName("npc_id");
            b.Property<float>("PosX").HasColumnType("real").HasColumnName("pos_x");
            b.Property<float>("PosY").HasColumnType("real").HasColumnName("pos_y");
            b.Property<float>("PosZ").HasColumnType("real").HasColumnName("pos_z");
            b.Property<int>("Yaw").ValueGeneratedOnAdd().HasColumnType("integer").HasDefaultValue(0).HasColumnName("yaw");
            b.Property<int>("ZoneId").HasColumnType("integer").HasColumnName("zone_id");

            b.HasKey("Id");
            b.HasIndex("NpcId").HasDatabaseName("ix_static_npc_spawns_npc_id");
            b.HasIndex("ZoneId").HasDatabaseName("ix_static_npc_spawns_zone_id");
            b.ToTable("static_npc_spawns");
        });

        modelBuilder.Entity("LibertyCore.Shared.Persistence.LocalizationStringEntity", b =>
        {
            b.Property<string>("StringKey").HasMaxLength(192).HasColumnType("character varying(192)").HasColumnName("string_key");
            b.Property<string>("EnText").IsRequired().HasColumnType("text").HasColumnName("en_text");

            b.HasKey("StringKey");
            b.ToTable("localization_strings");
        });

        modelBuilder.Entity("LibertyCore.Shared.Persistence.AccountEntity", b =>
        {
            b.Navigation("Characters");
        });

        modelBuilder.Entity("LibertyCore.Shared.Persistence.WorldServerEntity", b =>
        {
            b.Navigation("Characters");
        });

        modelBuilder.Entity("LibertyCore.Shared.Persistence.CharacterEntity", b =>
        {
            b.Navigation("EquipmentItems");
            b.Navigation("InventoryItems");
            b.Navigation("Skills");
        });
    }
}
