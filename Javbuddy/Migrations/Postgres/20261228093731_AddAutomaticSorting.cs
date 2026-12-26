using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Javbuddy.Migrations.Postgres;

/// <inheritdoc />
public partial class _20261228093731_AddAutomaticSorting : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "SortByHand",
            table: "TorrentDownloads",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateTable(
            name: "AutomaticSortSettings",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                PrepareFinished = table.Column<bool>(type: "boolean", nullable: false),
                SortWhenReady = table.Column<bool>(type: "boolean", nullable: false),
                Destination = table.Column<string>(type: "text", nullable: true),
                OnlyMissingMovies = table.Column<bool>(type: "boolean", nullable: false),
                DeleteAfterSorting = table.Column<bool>(type: "boolean", nullable: false),
                ExcludedIndexers = table.Column<string>(type: "text", nullable: false)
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
