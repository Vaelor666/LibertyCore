using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LibertyCore.Shared.Persistence.Migrations;

[DbContext(typeof(LibertyCoreDbContext))]
[Migration("20261206015500_AddClientReferenceTables")]
public sealed class AddClientReferenceTables : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            DROP TABLE IF EXISTS npc_spawn_templates CASCADE;
            DROP TABLE IF EXISTS static_npc_spawns CASCADE;
            DROP TABLE IF EXISTS npc_templates CASCADE;
            DROP TABLE IF EXISTS zone_safe_points CASCADE;
            DROP TABLE IF EXISTS quest_templates CASCADE;
            DROP TABLE IF EXISTS skill_templates CASCADE;
            DROP TABLE IF EXISTS item_templates CASCADE;
            DROP TABLE IF EXISTS localization_strings CASCADE;

            CREATE TABLE item_templates (
                item_id integer NOT NULL,
                name_key character varying(128) NOT NULL,
                display_name character varying(256) NOT NULL,
                category character varying(64) NOT NULL,
                equip_slot integer NULL,
                item_slot_index integer NULL,
                weapon_type character varying(64) NOT NULL,
                grade integer NOT NULL DEFAULT 0,
                raw_properties_json jsonb NOT NULL,
                CONSTRAINT "PK_item_templates" PRIMARY KEY (item_id)
            );
            CREATE INDEX ix_item_templates_name_key ON item_templates (name_key);
            CREATE INDEX ix_item_templates_equip_slot ON item_templates (equip_slot);
            CREATE INDEX ix_item_templates_category ON item_templates (category);

            CREATE TABLE skill_templates (
                skill_id integer NOT NULL,
                name_key character varying(128) NOT NULL,
                display_name character varying(256) NOT NULL,
                weapon_type character varying(64) NOT NULL,
                skill_group_id integer NULL,
                default_variant_id integer NOT NULL DEFAULT 1,
                cooldown_ms integer NOT NULL DEFAULT 0,
                mana_cost integer NOT NULL DEFAULT 0,
                range_cm integer NOT NULL DEFAULT 0,
                raw_properties_json jsonb NOT NULL,
                CONSTRAINT "PK_skill_templates" PRIMARY KEY (skill_id)
            );
            CREATE INDEX ix_skill_templates_name_key ON skill_templates (name_key);
            CREATE INDEX ix_skill_templates_weapon_type ON skill_templates (weapon_type);

            CREATE TABLE quest_templates (
                quest_id integer NOT NULL,
                name_key character varying(128) NOT NULL,
                display_name character varying(256) NOT NULL,
                chapter character varying(128) NOT NULL,
                objectives_json jsonb NOT NULL,
                rewards_json jsonb NOT NULL,
                CONSTRAINT "PK_quest_templates" PRIMARY KEY (quest_id)
            );
            CREATE INDEX ix_quest_templates_name_key ON quest_templates (name_key);

            CREATE TABLE npc_templates (
                npc_id integer NOT NULL,
                name_key character varying(128) NOT NULL,
                display_name character varying(256) NOT NULL,
                level integer NOT NULL DEFAULT 1,
                max_hp integer NOT NULL DEFAULT 1000,
                move_speed real NOT NULL DEFAULT 400.0,
                is_hostile boolean NOT NULL DEFAULT FALSE,
                raw_properties_json jsonb NOT NULL,
                CONSTRAINT "PK_npc_templates" PRIMARY KEY (npc_id)
            );
            CREATE INDEX ix_npc_templates_name_key ON npc_templates (name_key);

            CREATE TABLE zone_safe_points (
                id integer NOT NULL,
                zone_id integer NOT NULL,
                name character varying(128) NOT NULL,
                pos_x real NOT NULL,
                pos_y real NOT NULL,
                pos_z real NOT NULL,
                yaw integer NOT NULL DEFAULT 0,
                is_default_spawn boolean NOT NULL DEFAULT FALSE,
                CONSTRAINT "PK_zone_safe_points" PRIMARY KEY (id)
            );
            CREATE INDEX ix_zone_safe_points_zone_default ON zone_safe_points (zone_id, is_default_spawn);

            CREATE TABLE static_npc_spawns (
                id bigint NOT NULL,
                zone_id integer NOT NULL,
                npc_id integer NOT NULL,
                pos_x real NOT NULL,
                pos_y real NOT NULL,
                pos_z real NOT NULL,
                yaw integer NOT NULL DEFAULT 0,
                CONSTRAINT "PK_static_npc_spawns" PRIMARY KEY (id)
            );
            CREATE INDEX ix_static_npc_spawns_zone_id ON static_npc_spawns (zone_id);
            CREATE INDEX ix_static_npc_spawns_npc_id ON static_npc_spawns (npc_id);

            CREATE TABLE localization_strings (
                string_key character varying(192) NOT NULL,
                en_text text NOT NULL,
                CONSTRAINT "PK_localization_strings" PRIMARY KEY (string_key)
            );

            INSERT INTO zone_safe_points (id, zone_id, name, pos_x, pos_y, pos_z, yaw, is_default_spawn)
            VALUES
                (2020201, 20202, 'Tutorial Island Spawn', -856133.625, 630478.1875, -51117.01171875, 37864, TRUE),
                (2021201, 20212, 'Open World Safe Place', -881360.25, 617221.8125, -43119.6171875, 104068, TRUE)
            ON CONFLICT (id) DO NOTHING;

            INSERT INTO item_templates (item_id, name_key, display_name, category, equip_slot, item_slot_index, weapon_type, grade, raw_properties_json)
            VALUES
                (20084002, 'Starter_Weapon_MainHand', 'Starter Greatsword', 'Weapon', 7, 0, 'Greatsword', 1, '{}'::jsonb),
                (20024002, 'Starter_Weapon_OffHand', 'Starter Crossbow', 'Weapon', 8, 2, 'Crossbow', 1, '{}'::jsonb),
                (21244002, 'Starter_Armor_Head', 'Starter Hood', 'Armor', 11, 8, '', 1, '{}'::jsonb),
                (21484002, 'Starter_Armor_Chest', 'Starter Tunic', 'Armor', 12, 10, '', 1, '{}'::jsonb),
                (21264002, 'Starter_Armor_Gloves', 'Starter Gloves', 'Armor', 13, 12, '', 1, '{}'::jsonb),
                (21304002, 'Starter_Armor_Legs', 'Starter Greaves', 'Armor', 14, 14, '', 1, '{}'::jsonb),
                (30200004, 'Starter_Consumable_RecoveryCrystal', 'Recovery Crystal', 'Consumable', NULL, NULL, '', 1, '{}'::jsonb)
            ON CONFLICT (item_id) DO NOTHING;

            INSERT INTO quest_templates (quest_id, name_key, display_name, chapter, objectives_json, rewards_json)
            VALUES
                (404244, 'Quest_404244_Title', 'Knocking on the Guild Base Gate...', 'Prologue', '[{"stage":1,"objective":"Follow tutorial opening guidance"}]'::jsonb, '[]'::jsonb)
            ON CONFLICT (quest_id) DO NOTHING;

            INSERT INTO npc_templates (npc_id, name_key, display_name, level, max_hp, move_speed, is_hostile, raw_properties_json)
            VALUES
                (1, 'Player_Default', 'Player Character Baseline', 1, 1250, 600.0, FALSE, '{}'::jsonb)
            ON CONFLICT (npc_id) DO NOTHING;

            INSERT INTO localization_strings (string_key, en_text)
            VALUES
                ('Quest_404244_Title', 'Knocking on the Guild Base Gate...'),
                ('Starter_Weapon_MainHand', 'Starter Main-Hand Weapon'),
                ('Starter_Weapon_OffHand', 'Starter Off-Hand Weapon'),
                ('Starter_Consumable_RecoveryCrystal', 'Recovery Crystal')
            ON CONFLICT (string_key) DO NOTHING;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            DROP TABLE IF EXISTS localization_strings CASCADE;
            DROP TABLE IF EXISTS static_npc_spawns CASCADE;
            DROP TABLE IF EXISTS npc_templates CASCADE;
            DROP TABLE IF EXISTS zone_safe_points CASCADE;
            DROP TABLE IF EXISTS quest_templates CASCADE;
            DROP TABLE IF EXISTS skill_templates CASCADE;
            DROP TABLE IF EXISTS item_templates CASCADE;
            """);
    }
}
