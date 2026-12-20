using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Javbuddy.Migrations.Sqlite;

/// <summary>qBittorrent authenticates with an API key instead of a username and password. The stored username and
/// password are dropped, not carried over: an add + drop, never a rename, so no old credential ends up in ApiKey.</summary>
public partial class _20261203091745_QBittorrentApiKey : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "ApiKey",
            table: "QBittorrentSettings",
            type: "TEXT",
            maxLength: 200,
            nullable: true);

        migrationBuilder.DropColumn(
            name: "Username",
            table: "QBittorrentSettings");

        migrationBuilder.DropColumn(
            name: "Password",
            table: "QBittorrentSettings");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "ApiKey",
            table: "QBittorrentSettings");

        migrationBuilder.AddColumn<string>(
            name: "Username",
            table: "QBittorrentSettings",
            type: "TEXT",
            maxLength: 200,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Password",
            table: "QBittorrentSettings",
            type: "TEXT",
            maxLength: 200,
            nullable: true);
    }
}
