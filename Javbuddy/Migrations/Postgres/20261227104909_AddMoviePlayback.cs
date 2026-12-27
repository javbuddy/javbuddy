using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Javbuddy.Migrations.Postgres;

/// <inheritdoc />
public partial class _20261227104909_AddMoviePlayback : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "MoviePlaybacks",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                MovieId = table.Column<int>(type: "integer", nullable: false),
                Source = table.Column<string>(type: "text", nullable: false),
                Kind = table.Column<string>(type: "text", nullable: false),
                SceneId = table.Column<int>(type: "integer", nullable: true),
                HighlightId = table.Column<int>(type: "integer", nullable: true),
                ClipSeconds = table.Column<double>(type: "double precision", nullable: true),
                StartedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                SecondsPlayed = table.Column<double>(type: "double precision", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_MoviePlaybacks", x => x.Id);
                table.ForeignKey(
                    name: "FK_MoviePlaybacks_MovieHighlights_HighlightId",
                    column: x => x.HighlightId,
                    principalTable: "MovieHighlights",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "FK_MoviePlaybacks_Movies_MovieId",
                    column: x => x.MovieId,
                    principalTable: "Movies",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_MoviePlaybacks_Scenes_SceneId",
                    column: x => x.SceneId,
                    principalTable: "Scenes",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "WatchHistorySettings",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                Enabled = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_WatchHistorySettings", x => x.Id));

        migrationBuilder.CreateTable(
            name: "MoviePlaybackApexes",
            columns: table => new
            {
                PlaybackId = table.Column<int>(type: "integer", nullable: false),
                ApexId = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_MoviePlaybackApexes", x => new { x.PlaybackId, x.ApexId });
                table.ForeignKey(
                    name: "FK_MoviePlaybackApexes_MovieApexes_ApexId",
                    column: x => x.ApexId,
                    principalTable: "MovieApexes",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_MoviePlaybackApexes_MoviePlaybacks_PlaybackId",
                    column: x => x.PlaybackId,
                    principalTable: "MoviePlaybacks",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_MoviePlaybackApexes_ApexId",
            table: "MoviePlaybackApexes",
            column: "ApexId");

        migrationBuilder.CreateIndex(
            name: "IX_MoviePlaybacks_HighlightId",
            table: "MoviePlaybacks",
            column: "HighlightId");

        migrationBuilder.CreateIndex(
            name: "IX_MoviePlaybacks_MovieId",
            table: "MoviePlaybacks",
            column: "MovieId");

        migrationBuilder.CreateIndex(
            name: "IX_MoviePlaybacks_SceneId",
            table: "MoviePlaybacks",
            column: "SceneId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "MoviePlaybackApexes");

        migrationBuilder.DropTable(
            name: "WatchHistorySettings");

        migrationBuilder.DropTable(
            name: "MoviePlaybacks");
    }
}
