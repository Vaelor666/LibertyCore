using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LibertyCore.Shared.Persistence.Migrations;

[DbContext(typeof(LibertyCoreDbContext))]
[Migration("20261207120000_DropStaticTemplateTables")]
public partial class DropStaticTemplateTables : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TABLE IF EXISTS
                localization_strings,
                item_templates,
                skill_templates,
                skill_effects,
                skill_sets,
                skillset_combos,
                quest_templates,
                npc_templates,
                static_npc_spawns,
                zone_safe_points
            CASCADE;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Static client reference tables are replaced by JSON/in-memory catalogs.
    }
}
