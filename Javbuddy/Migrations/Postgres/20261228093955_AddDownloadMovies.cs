using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Javbuddy.Migrations.Postgres;

/// <inheritdoc />
public partial class _20261228093955_AddDownloadMovies : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "Later",
            table: "TorrentMerges",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<bool>(
            name: "DeleteWhenSorted",
            table: "TorrentDownloads",
            type: "boolean",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "TorrentDownloadMovies",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                TorrentDownloadId = table.Column<int>(type: "integer", nullable: false),
                MovieId = table.Column<int>(type: "integer", nullable: true),
                MovieCode = table.Column<string>(type: "text", nullable: false),
                Files = table.Column<string>(type: "text", nullable: false),
                LeftOut = table.Column<bool>(type: "boolean", nullable: false),
                SortedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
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
