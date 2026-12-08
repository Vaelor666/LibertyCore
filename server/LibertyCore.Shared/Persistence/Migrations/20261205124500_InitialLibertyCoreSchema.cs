using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace LibertyCore.Shared.Persistence.Migrations;

[DbContext(typeof(LibertyCoreDbContext))]
[Migration("20261205124500_InitialLibertyCoreSchema")]
public sealed class InitialLibertyCoreSchema : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "accounts",
            columns: table => new
            {
                account_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                account_guid = table.Column<Guid>(type: "uuid", nullable: false),
                username = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                steam_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                auth_provider = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                session_token = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                session_expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                last_login_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_accounts", x => x.account_id);
            });

        migrationBuilder.CreateTable(
            name: "world_servers",
            columns: table => new
            {
                world_id = table.Column<int>(type: "integer", nullable: false),
                world_code = table.Column<int>(type: "integer", nullable: false),
                region_code = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                name = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                gateway_host = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                gateway_port = table.Column<int>(type: "integer", nullable: false),
                world_port = table.Column<int>(type: "integer", nullable: false),
                status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                population = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_world_servers", x => x.world_id);
            });

        migrationBuilder.CreateTable(
            name: "characters",
            columns: table => new
            {
                character_id = table.Column<long>(type: "bigint", nullable: false),
                character_guid = table.Column<long>(type: "bigint", nullable: false),
                account_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                world_id = table.Column<int>(type: "integer", nullable: false),
                world_code = table.Column<int>(type: "integer", nullable: false),
                slot_index = table.Column<int>(type: "integer", nullable: false),
                name = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                body_type = table.Column<int>(type: "integer", nullable: false),
                appearance_blob = table.Column<byte[]>(type: "bytea", nullable: false),
                level = table.Column<int>(type: "integer", nullable: false),
                experience = table.Column<long>(type: "bigint", nullable: false),
                zone_id = table.Column<int>(type: "integer", nullable: false),
                pos_x = table.Column<float>(type: "real", nullable: false),
                pos_y = table.Column<float>(type: "real", nullable: false),
                pos_z = table.Column<float>(type: "real", nullable: false),
                yaw = table.Column<int>(type: "integer", nullable: false),
                guild_name = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                last_transfer_ticket = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                last_played_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_characters", x => x.character_id);
                table.ForeignKey(
                    name: "FK_characters_accounts_account_id",
                    column: x => x.account_id,
                    principalTable: "accounts",
                    principalColumn: "account_id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_characters_world_servers_world_id",
                    column: x => x.world_id,
                    principalTable: "world_servers",
                    principalColumn: "world_id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "character_equipment",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                character_id = table.Column<long>(type: "bigint", nullable: false),
                equip_slot = table.Column<int>(type: "integer", nullable: false),
                item_template_id = table.Column<int>(type: "integer", nullable: false),
                item_guid = table.Column<long>(type: "bigint", nullable: false),
                enhancement_level = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_character_equipment", x => x.id);
                table.ForeignKey(
                    name: "FK_character_equipment_characters_character_id",
                    column: x => x.character_id,
                    principalTable: "characters",
                    principalColumn: "character_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "character_inventory",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                character_id = table.Column<long>(type: "bigint", nullable: false),
                bag_slot = table.Column<int>(type: "integer", nullable: false),
                item_template_id = table.Column<int>(type: "integer", nullable: false),
                quantity = table.Column<int>(type: "integer", nullable: false),
                item_guid = table.Column<long>(type: "bigint", nullable: false),
                acquired_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_character_inventory", x => x.id);
                table.ForeignKey(
                    name: "FK_character_inventory_characters_character_id",
                    column: x => x.character_id,
                    principalTable: "characters",
                    principalColumn: "character_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.InsertData(
            table: "world_servers",
            columns: ["world_id", "gateway_host", "gateway_port", "name", "population", "region_code", "status", "world_code", "world_port"],
            columnTypes: ["integer", "character varying(64)", "integer", "character varying(64)", "integer", "character varying(16)", "character varying(32)", "integer", "integer"],
            values: [10858, "127.0.0.1", 10000, "LibertyCore Local", 0, "AS", "Good", 84, 11000]);

        migrationBuilder.CreateIndex(
            name: "ix_accounts_account_guid",
            table: "accounts",
            column: "account_guid",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_character_equipment_char_slot",
            table: "character_equipment",
            columns: ["character_id", "equip_slot"],
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_character_inventory_char_slot",
            table: "character_inventory",
            columns: ["character_id", "bag_slot"],
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_characters_account_world_slot",
            table: "characters",
            columns: ["account_id", "world_id", "slot_index"],
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_characters_character_guid",
            table: "characters",
            column: "character_guid",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_characters_name",
            table: "characters",
            column: "name",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_characters_world_id",
            table: "characters",
            column: "world_id");

        migrationBuilder.CreateIndex(
            name: "ix_world_servers_world_code",
            table: "world_servers",
            column: "world_code",
            unique: true);

        migrationBuilder.Sql("CREATE UNIQUE INDEX IF NOT EXISTS ix_characters_name_ci ON characters (LOWER(name));");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP INDEX IF EXISTS ix_characters_name_ci;");
        migrationBuilder.DropTable(name: "character_equipment");
        migrationBuilder.DropTable(name: "character_inventory");
        migrationBuilder.DropTable(name: "characters");
        migrationBuilder.DropTable(name: "accounts");
        migrationBuilder.DropTable(name: "world_servers");
    }
}
