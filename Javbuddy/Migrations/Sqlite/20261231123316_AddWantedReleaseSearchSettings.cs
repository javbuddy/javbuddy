using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Javbuddy.Migrations.Sqlite;

/// <inheritdoc />
public partial class _20261231123316_AddWantedReleaseSearchSettings : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // The defaults of ProwlarrSettings, not the generated 0 and "", so the search of an existing install goes on as before.
        migrationBuilder.AddColumn<int>(
            name: "MinimumSeeders",
            table: "ProwlarrSettings",
            type: "INTEGER",
            nullable: false,
            defaultValue: 1);

        migrationBuilder.AddColumn<string>(
            name: "SearchAgain",
            table: "ProwlarrSettings",
            type: "TEXT",
            maxLength: 20,
            nullable: false,
            defaultValue: "LessOften");

        migrationBuilder.AddColumn<string>(
            name: "SearchIndexers",
            table: "ProwlarrSettings",
            type: "TEXT",
            nullable: false,
            defaultValue: "[]");

        migrationBuilder.AddColumn<int>(
            name: "SearchIntervalHours",
            table: "ProwlarrSettings",
            type: "INTEGER",
            nullable: false,
            defaultValue: 1);

        migrationBuilder.AddColumn<int>(
            name: "SearchesPerRun",
            table: "ProwlarrSettings",
            type: "INTEGER",
            nullable: false,
            defaultValue: 10);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "MinimumSeeders",
            table: "ProwlarrSettings");

        migrationBuilder.DropColumn(
            name: "SearchAgain",
            table: "ProwlarrSettings");

        migrationBuilder.DropColumn(
            name: "SearchIndexers",
            table: "ProwlarrSettings");

        migrationBuilder.DropColumn(
            name: "SearchIntervalHours",
            table: "ProwlarrSettings");

        migrationBuilder.DropColumn(
            name: "SearchesPerRun",
            table: "ProwlarrSettings");
    }
}
