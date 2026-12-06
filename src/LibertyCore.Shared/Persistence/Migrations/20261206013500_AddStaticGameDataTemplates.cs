using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LibertyCore.Shared.Persistence.Migrations;

[DbContext(typeof(LibertyCoreDbContext))]
[Migration("20261206013500_AddStaticGameDataTemplates")]
public sealed class AddStaticGameDataTemplates : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "item_templates",
            columns: table => new
            {
                item_template_id = table.Column<int>(type: "integer", nullable: false),
                row_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                category = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                sub_category = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                equip_slot = table.Column<int>(type: "integer", nullable: true),
                item_slot_index = table.Column<int>(type: "integer", nullable: true),
                rarity = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                max_stack = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                required_level = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                raw_properties_json = table.Column<string>(type: "jsonb", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_item_templates", x => x.item_template_id);
            });

        migrationBuilder.CreateIndex(
            name: "ix_item_templates_row_key",
            table: "item_templates",
            column: "row_key");

        migrationBuilder.CreateIndex(
            name: "ix_item_templates_equip_slot",
            table: "item_templates",
            column: "equip_slot");

        migrationBuilder.CreateTable(
            name: "skill_templates",
            columns: table => new
            {
                skill_id = table.Column<int>(type: "integer", nullable: false),
                row_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                weapon_type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                skill_group_id = table.Column<int>(type: "integer", nullable: true),
                default_variant_id = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                cooldown_ms = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                mp_cost = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                stamina_cost = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                max_level = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                is_passive = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                raw_properties_json = table.Column<string>(type: "jsonb", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_skill_templates", x => x.skill_id);
            });

        migrationBuilder.CreateIndex(
            name: "ix_skill_templates_row_key",
            table: "skill_templates",
            column: "row_key");

        migrationBuilder.CreateTable(
            name: "quest_templates",
            columns: table => new
            {
                quest_id = table.Column<int>(type: "integer", nullable: false),
                row_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                title = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                quest_type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                zone_id = table.Column<int>(type: "integer", nullable: true),
                prerequisite_quest_id = table.Column<int>(type: "integer", nullable: true),
                next_quest_id = table.Column<int>(type: "integer", nullable: true),
                min_level = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                stages_json = table.Column<string>(type: "jsonb", nullable: false),
                rewards_json = table.Column<string>(type: "jsonb", nullable: false),
                raw_properties_json = table.Column<string>(type: "jsonb", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_quest_templates", x => x.quest_id);
            });

        migrationBuilder.CreateIndex(
            name: "ix_quest_templates_row_key",
            table: "quest_templates",
            column: "row_key");

        migrationBuilder.CreateIndex(
            name: "ix_quest_templates_zone_id",
            table: "quest_templates",
            column: "zone_id");

        migrationBuilder.CreateTable(
            name: "zone_safe_points",
            columns: table => new
            {
                safe_point_id = table.Column<int>(type: "integer", nullable: false),
                row_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                zone_id = table.Column<int>(type: "integer", nullable: false),
                name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                pos_x = table.Column<float>(type: "real", nullable: false),
                pos_y = table.Column<float>(type: "real", nullable: false),
                pos_z = table.Column<float>(type: "real", nullable: false),
                yaw = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                is_default_respawn = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                is_waypoint = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                raw_properties_json = table.Column<string>(type: "jsonb", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_zone_safe_points", x => x.safe_point_id);
            });

        migrationBuilder.CreateIndex(
            name: "ix_zone_safe_points_row_key",
            table: "zone_safe_points",
            column: "row_key");

        migrationBuilder.CreateIndex(
            name: "ix_zone_safe_points_zone_default",
            table: "zone_safe_points",
            columns: ["zone_id", "is_default_respawn"]);

        migrationBuilder.CreateTable(
            name: "npc_spawn_templates",
            columns: table => new
            {
                npc_spawn_id = table.Column<long>(type: "bigint", nullable: false),
                row_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                npc_template_id = table.Column<int>(type: "integer", nullable: false),
                name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                zone_id = table.Column<int>(type: "integer", nullable: false),
                pos_x = table.Column<float>(type: "real", nullable: false),
                pos_y = table.Column<float>(type: "real", nullable: false),
                pos_z = table.Column<float>(type: "real", nullable: false),
                yaw = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                scale = table.Column<float>(type: "real", nullable: false, defaultValue: 1.0f),
                level = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                is_friendly = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                interaction_type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                raw_properties_json = table.Column<string>(type: "jsonb", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_npc_spawn_templates", x => x.npc_spawn_id);
            });

        migrationBuilder.CreateIndex(
            name: "ix_npc_spawn_templates_row_key",
            table: "npc_spawn_templates",
            column: "row_key");

        migrationBuilder.CreateIndex(
            name: "ix_npc_spawn_templates_zone_id",
            table: "npc_spawn_templates",
            column: "zone_id");

        // Seed verified baseline safe points, starter gear/potion, and tutorial quest 404244 (idempotent).
        migrationBuilder.Sql(
            """
            INSERT INTO zone_safe_points (safe_point_id, row_key, zone_id, name, pos_x, pos_y, pos_z, yaw, is_default_respawn, is_waypoint, raw_properties_json, updated_at)
            VALUES
                (2020201, 'SafePoint_Tutorial_TalkingIsland', 20202, 'Tutorial Island Spawn', -856133.625, 630478.1875, -51117.01171875, 37864, TRUE, FALSE, '{}'::jsonb, NOW()),
                (2021201, 'SafePoint_OpenWorld_Kastleton', 20212, 'Open World Safe Place', -881360.25, 617221.8125, -43119.6171875, 104068, TRUE, TRUE, '{}'::jsonb, NOW())
            ON CONFLICT (safe_point_id) DO NOTHING;

            INSERT INTO item_templates (item_template_id, row_key, name, category, sub_category, equip_slot, item_slot_index, rarity, max_stack, required_level, raw_properties_json, updated_at)
            VALUES
                (20084002, 'Starter_Weapon_MainHand', 'Starter Main Weapon', 'Weapon', 'Sword', 7, 0, 1, 1, 1, '{}'::jsonb, NOW()),
                (20024002, 'Starter_Weapon_OffHand', 'Starter Off-Hand Weapon', 'Weapon', 'Dagger', 8, 2, 1, 1, 1, '{}'::jsonb, NOW()),
                (21244002, 'Starter_Armor_Head', 'Starter Headgear', 'Armor', 'Helmet', 11, 8, 1, 1, 1, '{}'::jsonb, NOW()),
                (21484002, 'Starter_Armor_Chest', 'Starter Chest Armor', 'Armor', 'Chest', 12, 10, 1, 1, 1, '{}'::jsonb, NOW()),
                (21264002, 'Starter_Armor_Hands', 'Starter Gloves', 'Armor', 'Gloves', 13, 12, 1, 1, 1, '{}'::jsonb, NOW()),
                (21304002, 'Starter_Armor_Legs', 'Starter Greaves', 'Armor', 'Boots', 14, 14, 1, 1, 1, '{}'::jsonb, NOW()),
                (30200004, 'Starter_Consumable_RecoveryCrystal', 'Recovery Crystal', 'Consumable', 'Potion', NULL, NULL, 1, 999, 1, '{}'::jsonb, NOW())
            ON CONFLICT (item_template_id) DO NOTHING;

            INSERT INTO quest_templates (quest_id, row_key, title, quest_type, zone_id, prerequisite_quest_id, next_quest_id, min_level, stages_json, rewards_json, raw_properties_json, updated_at)
            VALUES
                (404244, 'Quest_404244_Tutorial', 'Knocking on the Guild Base Gate...', 'Tutorial', 20202, NULL, NULL, 1, '[{"stage":1,"objective":"Follow tutorial opening guidance"}]'::jsonb, '[]'::jsonb, '{}'::jsonb, NOW())
            ON CONFLICT (quest_id) DO NOTHING;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "item_templates");
        migrationBuilder.DropTable(name: "skill_templates");
        migrationBuilder.DropTable(name: "quest_templates");
        migrationBuilder.DropTable(name: "zone_safe_points");
        migrationBuilder.DropTable(name: "npc_spawn_templates");
    }
}
