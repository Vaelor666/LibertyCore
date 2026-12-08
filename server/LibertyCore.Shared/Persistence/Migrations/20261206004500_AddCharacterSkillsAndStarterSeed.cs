using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace LibertyCore.Shared.Persistence.Migrations;

[DbContext(typeof(LibertyCoreDbContext))]
[Migration("20261206004500_AddCharacterSkillsAndStarterSeed")]
public sealed class AddCharacterSkillsAndStarterSeed : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "character_skills",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                character_id = table.Column<long>(type: "bigint", nullable: false),
                skill_id = table.Column<int>(type: "integer", nullable: false),
                skill_level = table.Column<int>(type: "integer", nullable: false),
                equipped_variant_id = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                slot_index = table.Column<int>(type: "integer", nullable: false, defaultValue: -1),
                flags = table.Column<int>(type: "integer", nullable: false, defaultValue: 0)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_character_skills", x => x.id);
                table.ForeignKey(
                    name: "FK_character_skills_characters_character_id",
                    column: x => x.character_id,
                    principalTable: "characters",
                    principalColumn: "character_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_character_skills_char_skill",
            table: "character_skills",
            columns: ["character_id", "skill_id"],
            unique: true);

        // Seed starter weapons & armor for all existing characters (e.g. Vaelor) if missing.
        migrationBuilder.Sql(
            """
            INSERT INTO character_equipment (character_id, equip_slot, item_template_id, item_guid, enhancement_level)
            SELECT c.character_id, s.equip_slot, s.item_template_id, (2892951727577600000::bigint + (c.character_id % 1000000) + s.equip_slot), 0
            FROM characters c
            CROSS JOIN (VALUES
                (7, 20084002),
                (8, 20024002),
                (11, 21244002),
                (12, 21484002),
                (13, 21264002),
                (14, 21304002)
            ) AS s(equip_slot, item_template_id)
            ON CONFLICT (character_id, equip_slot) DO NOTHING;

            INSERT INTO character_inventory (character_id, bag_slot, item_template_id, quantity, item_guid, acquired_at)
            SELECT c.character_id, 1, 30200004, 100, (2892951727577700000::bigint + (c.character_id % 1000000)), NOW()
            FROM characters c
            ON CONFLICT (character_id, bag_slot) DO NOTHING;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "character_skills");
    }
}
