using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Javbuddy.Migrations.Postgres;

/// <inheritdoc />
public partial class _20261222123406_AddJellyfinLookupBackoff : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>(
            name: "JellyfinRetryAt",
            table: "Movies",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "JellyfinCheckedAt",
            table: "Actors",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "JellyfinRetryAt",
            table: "Actors",
            type: "timestamp with time zone",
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
