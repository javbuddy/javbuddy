using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Javbuddy.Migrations.Sqlite;

/// <inheritdoc />
public partial class _20261228093953_AddDownloadMovies : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "Later",
            table: "TorrentMerges",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<bool>(
            name: "DeleteWhenSorted",
            table: "TorrentDownloads",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "TorrentDownloadMovies",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                TorrentDownloadId = table.Column<int>(type: "INTEGER", nullable: false),
                MovieId = table.Column<int>(type: "INTEGER", nullable: true),
                MovieCode = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                Files = table.Column<string>(type: "TEXT", nullable: false),
                LeftOut = table.Column<bool>(type: "INTEGER", nullable: false),
                SortedAt = table.Column<DateTime>(type: "TEXT", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_TorrentDownloadMovies", x => x.Id);
                table.ForeignKey(
                    name: "FK_TorrentDownloadMovies_Movies_MovieId",
                    column: x => x.MovieId,
                    principalTable: "Movies",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "FK_TorrentDownloadMovies_TorrentDownloads_TorrentDownloadId",
                    column: x => x.TorrentDownloadId,
                    principalTable: "TorrentDownloads",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_TorrentDownloadMovies_MovieId",
            table: "TorrentDownloadMovies",
            column: "MovieId");

        migrationBuilder.CreateIndex(
            name: "IX_TorrentDownloadMovies_TorrentDownloadId",
            table: "TorrentDownloadMovies",
            column: "TorrentDownloadId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "TorrentDownloadMovies");

        migrationBuilder.DropColumn(
            name: "Later",
            table: "TorrentMerges");

        migrationBuilder.DropColumn(
            name: "DeleteWhenSorted",
            table: "TorrentDownloads");
    }
}
