using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Javbuddy.Migrations.Postgres;

/// <inheritdoc />
public partial class _20261231110255_AddNfoSettings : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "MadeAutomatically",
            table: "NfoGenerations",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<string>(
            name: "ReplacedByHash",
            table: "NfoGenerations",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<long>(
            name: "NfoImportedLastWriteUtc",
            table: "Movies",
            type: "bigint",
            nullable: true);

        migrationBuilder.AddColumn<long>(
            name: "NfoImportedSize",
            table: "Movies",
            type: "bigint",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "NfoSettings",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                AutoResolveDrift = table.Column<string>(type: "text", nullable: false)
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
