using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Javbuddy.Migrations.Postgres;

/// <inheritdoc />
public partial class _20261228094228_AddKeepSeeding : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "DeleteWhenSeeded",
            table: "TorrentDownloads",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<double>(
            name: "Ratio",
            table: "TorrentDownloads",
            type: "double precision",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "SeedDays",
            table: "TorrentDownloads",
            type: "integer",
            nullable: true);

        migrationBuilder.AddColumn<double>(
            name: "SeedRatio",
            table: "TorrentDownloads",
            type: "double precision",
            nullable: true);

        migrationBuilder.AddColumn<long>(
            name: "SeedingSeconds",
            table: "TorrentDownloads",
            type: "bigint",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "TrackerHost",
            table: "TorrentDownloads",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "SeedRules",
            table: "AutomaticSortSettings",
            type: "text",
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
