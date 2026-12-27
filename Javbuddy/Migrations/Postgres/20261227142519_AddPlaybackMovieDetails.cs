using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Javbuddy.Migrations.Postgres;

/// <inheritdoc />
public partial class _20261227142519_AddPlaybackMovieDetails : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_MoviePlaybacks_HighlightId",
            table: "MoviePlaybacks");

        migrationBuilder.DropIndex(
            name: "IX_MoviePlaybacks_MovieId",
            table: "MoviePlaybacks");

        migrationBuilder.DropIndex(
            name: "IX_MoviePlaybacks_SceneId",
            table: "MoviePlaybacks");

        migrationBuilder.DropIndex(
            name: "IX_MoviePlaybackApexes_ApexId",
            table: "MoviePlaybackApexes");

        migrationBuilder.AddColumn<string>(
            name: "MovieCode",
            table: "MoviePlaybacks",
            type: "citext",
            nullable: false,
            defaultValue: "");

        migrationBuilder.AddColumn<double>(
            name: "MovieSeconds",
            table: "MoviePlaybacks",
            type: "double precision",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "MovieTitle",
            table: "MoviePlaybacks",
            type: "text",
            nullable: true);

        migrationBuilder.Sql(
            """
            UPDATE "MoviePlaybacks" SET
                "MovieCode" = (SELECT "Code" FROM "Movies" WHERE "Movies"."Id" = "MoviePlaybacks"."MovieId"),
                "MovieTitle" = (SELECT COALESCE("MetaTitle", "Title") FROM "Movies" WHERE "Movies"."Id" = "MoviePlaybacks"."MovieId"),
                "MovieSeconds" = (SELECT "MediaDurationSeconds" FROM "Movies" WHERE "Movies"."Id" = "MoviePlaybacks"."MovieId");
            """);

        migrationBuilder.CreateIndex(
            name: "IX_MoviePlaybacks_HighlightId_Kind_SecondsPlayed_ClipSeconds_S~",
            table: "MoviePlaybacks",
            columns: new[] { "HighlightId", "Kind", "SecondsPlayed", "ClipSeconds", "StartedAt" });

        migrationBuilder.CreateIndex(
            name: "IX_MoviePlaybacks_MovieCode_Kind_SecondsPlayed_MovieSeconds_Mo~",
            table: "MoviePlaybacks",
            columns: new[] { "MovieCode", "Kind", "SecondsPlayed", "MovieSeconds", "MovieId" });

        migrationBuilder.CreateIndex(
            name: "IX_MoviePlaybacks_MovieId_Kind_SecondsPlayed_MovieSeconds_Star~",
            table: "MoviePlaybacks",
            columns: new[] { "MovieId", "Kind", "SecondsPlayed", "MovieSeconds", "StartedAt" });

        migrationBuilder.CreateIndex(
            name: "IX_MoviePlaybacks_SceneId_Kind_SecondsPlayed_ClipSeconds_Start~",
            table: "MoviePlaybacks",
            columns: new[] { "SceneId", "Kind", "SecondsPlayed", "ClipSeconds", "StartedAt" });

        migrationBuilder.CreateIndex(
            name: "IX_MoviePlaybacks_StartedAt_Kind_SecondsPlayed",
            table: "MoviePlaybacks",
            columns: new[] { "StartedAt", "Kind", "SecondsPlayed" });

        migrationBuilder.CreateIndex(
            name: "IX_MoviePlaybackApexes_ApexId_PlaybackId",
            table: "MoviePlaybackApexes",
            columns: new[] { "ApexId", "PlaybackId" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_MoviePlaybacks_HighlightId_Kind_SecondsPlayed_ClipSeconds_S~",
            table: "MoviePlaybacks");

        migrationBuilder.DropIndex(
            name: "IX_MoviePlaybacks_MovieCode_Kind_SecondsPlayed_MovieSeconds_Mo~",
            table: "MoviePlaybacks");

        migrationBuilder.DropIndex(
            name: "IX_MoviePlaybacks_MovieId_Kind_SecondsPlayed_MovieSeconds_Star~",
            table: "MoviePlaybacks");

        migrationBuilder.DropIndex(
            name: "IX_MoviePlaybacks_SceneId_Kind_SecondsPlayed_ClipSeconds_Start~",
            table: "MoviePlaybacks");

        migrationBuilder.DropIndex(
            name: "IX_MoviePlaybacks_StartedAt_Kind_SecondsPlayed",
            table: "MoviePlaybacks");

        migrationBuilder.DropIndex(
            name: "IX_MoviePlaybackApexes_ApexId_PlaybackId",
            table: "MoviePlaybackApexes");

        migrationBuilder.DropColumn(
            name: "MovieCode",
            table: "MoviePlaybacks");

        migrationBuilder.DropColumn(
            name: "MovieSeconds",
            table: "MoviePlaybacks");

        migrationBuilder.DropColumn(
            name: "MovieTitle",
            table: "MoviePlaybacks");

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

        migrationBuilder.CreateIndex(
            name: "IX_MoviePlaybackApexes_ApexId",
            table: "MoviePlaybackApexes",
            column: "ApexId");
    }
}
