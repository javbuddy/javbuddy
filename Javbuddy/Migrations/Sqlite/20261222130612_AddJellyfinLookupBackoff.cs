using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Javbuddy.Migrations.Sqlite;

/// <inheritdoc />
public partial class _20261222130612_AddJellyfinLookupBackoff : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>(
            name: "JellyfinRetryAt",
            table: "Movies",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "JellyfinCheckedAt",
            table: "Actors",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "JellyfinRetryAt",
            table: "Actors",
            type: "TEXT",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "JellyfinRetryAt",
            table: "Movies");

        migrationBuilder.DropColumn(
            name: "JellyfinCheckedAt",
            table: "Actors");

        migrationBuilder.DropColumn(
            name: "JellyfinRetryAt",
            table: "Actors");
    }
}
