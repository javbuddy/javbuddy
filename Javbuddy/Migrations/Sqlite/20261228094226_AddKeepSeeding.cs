using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Javbuddy.Migrations.Sqlite;

/// <inheritdoc />
public partial class _20261228094226_AddKeepSeeding : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "DeleteWhenSeeded",
            table: "TorrentDownloads",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<double>(
            name: "Ratio",
            table: "TorrentDownloads",
            type: "REAL",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "SeedDays",
            table: "TorrentDownloads",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<double>(
            name: "SeedRatio",
            table: "TorrentDownloads",
            type: "REAL",
            nullable: true);

        migrationBuilder.AddColumn<long>(
            name: "SeedingSeconds",
            table: "TorrentDownloads",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "TrackerHost",
            table: "TorrentDownloads",
            type: "TEXT",
            maxLength: 255,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "SeedRules",
            table: "AutomaticSortSettings",
            type: "TEXT",
            nullable: false,
            defaultValue: "[]");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "DeleteWhenSeeded",
            table: "TorrentDownloads");

        migrationBuilder.DropColumn(
            name: "Ratio",
            table: "TorrentDownloads");

        migrationBuilder.DropColumn(
            name: "SeedDays",
            table: "TorrentDownloads");

        migrationBuilder.DropColumn(
            name: "SeedRatio",
            table: "TorrentDownloads");

        migrationBuilder.DropColumn(
            name: "SeedingSeconds",
            table: "TorrentDownloads");

        migrationBuilder.DropColumn(
            name: "TrackerHost",
            table: "TorrentDownloads");

        migrationBuilder.DropColumn(
            name: "SeedRules",
            table: "AutomaticSortSettings");
    }
}
