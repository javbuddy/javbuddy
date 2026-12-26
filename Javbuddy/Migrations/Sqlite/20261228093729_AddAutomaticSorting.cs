using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Javbuddy.Migrations.Sqlite;

/// <inheritdoc />
public partial class _20261228093729_AddAutomaticSorting : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "SortByHand",
            table: "TorrentDownloads",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateTable(
            name: "AutomaticSortSettings",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                PrepareFinished = table.Column<bool>(type: "INTEGER", nullable: false),
                SortWhenReady = table.Column<bool>(type: "INTEGER", nullable: false),
                Destination = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                OnlyMissingMovies = table.Column<bool>(type: "INTEGER", nullable: false),
                DeleteAfterSorting = table.Column<bool>(type: "INTEGER", nullable: false),
                ExcludedIndexers = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_AutomaticSortSettings", x => x.Id));
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "AutomaticSortSettings");

        migrationBuilder.DropColumn(
            name: "SortByHand",
            table: "TorrentDownloads");
    }
}
