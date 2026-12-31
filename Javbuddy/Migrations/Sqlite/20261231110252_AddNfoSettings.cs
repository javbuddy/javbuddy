using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Javbuddy.Migrations.Sqlite;

/// <inheritdoc />
public partial class _20261231110252_AddNfoSettings : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "MadeAutomatically",
            table: "NfoGenerations",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<string>(
            name: "ReplacedByHash",
            table: "NfoGenerations",
            type: "TEXT",
            maxLength: 64,
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "NfoImportedLastWriteUtc",
            table: "Movies",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<long>(
            name: "NfoImportedSize",
            table: "Movies",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "NfoSettings",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                AutoResolveDrift = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_NfoSettings", x => x.Id));
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "NfoSettings");

        migrationBuilder.DropColumn(
            name: "MadeAutomatically",
            table: "NfoGenerations");

        migrationBuilder.DropColumn(
            name: "ReplacedByHash",
            table: "NfoGenerations");

        migrationBuilder.DropColumn(
            name: "NfoImportedLastWriteUtc",
            table: "Movies");

        migrationBuilder.DropColumn(
            name: "NfoImportedSize",
            table: "Movies");
    }
}
