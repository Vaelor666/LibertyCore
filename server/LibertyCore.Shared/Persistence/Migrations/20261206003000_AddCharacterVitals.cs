using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LibertyCore.Shared.Persistence.Migrations;

[DbContext(typeof(LibertyCoreDbContext))]
[Migration("20261206003000_AddCharacterVitals")]
public sealed class AddCharacterVitals : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "current_hp",
            table: "characters",
            type: "integer",
            nullable: false,
            defaultValue: 5562);

        migrationBuilder.AddColumn<int>(
            name: "current_mp",
            table: "characters",
            type: "integer",
            nullable: false,
            defaultValue: 3000);

        migrationBuilder.AddColumn<int>(
            name: "max_hp",
            table: "characters",
            type: "integer",
            nullable: false,
            defaultValue: 5562);

        migrationBuilder.AddColumn<int>(
            name: "max_mp",
            table: "characters",
            type: "integer",
            nullable: false,
            defaultValue: 3000);

        migrationBuilder.Sql(
            """
            UPDATE characters
            SET current_hp = 5562,
                max_hp = 5562,
                current_mp = 3000,
                max_mp = 3000
            WHERE current_hp <= 0 OR max_hp <= 0 OR current_mp <= 0 OR max_mp <= 0;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "current_hp", table: "characters");
        migrationBuilder.DropColumn(name: "current_mp", table: "characters");
        migrationBuilder.DropColumn(name: "max_hp", table: "characters");
        migrationBuilder.DropColumn(name: "max_mp", table: "characters");
    }
}
