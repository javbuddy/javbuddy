using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Javbuddy.Migrations.Postgres;

/// <inheritdoc />
public partial class _20261227160258_KeepCastOfDeletedMovies : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "ClipDetailsKept",
            table: "MoviePlaybacks",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<string>(
            name: "MovieDirector",
            table: "MoviePlaybacks",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "MovieIsVr",
            table: "MoviePlaybacks",
            type: "boolean",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "MovieLabel",
            table: "MoviePlaybacks",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "MovieReleaseYear",
            table: "MoviePlaybacks",
            type: "integer",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "MovieSeries",
            table: "MoviePlaybacks",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "MovieStudio",
            table: "MoviePlaybacks",
            type: "text",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "MoviePlaybackActors",
            columns: table => new
            {
                PlaybackId = table.Column<int>(type: "integer", nullable: false),
                ActorId = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_MoviePlaybackActors", x => new { x.PlaybackId, x.ActorId });
                table.ForeignKey(
                    name: "FK_MoviePlaybackActors_Actors_ActorId",
                    column: x => x.ActorId,
                    principalTable: "Actors",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_MoviePlaybackActors_MoviePlaybacks_PlaybackId",
                    column: x => x.PlaybackId,
                    principalTable: "MoviePlaybacks",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "MoviePlaybackTags",
            columns: table => new
            {
                PlaybackId = table.Column<int>(type: "integer", nullable: false),
                TagId = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_MoviePlaybackTags", x => new { x.PlaybackId, x.TagId });
                table.ForeignKey(
                    name: "FK_MoviePlaybackTags_MoviePlaybacks_PlaybackId",
                    column: x => x.PlaybackId,
                    principalTable: "MoviePlaybacks",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_MoviePlaybackTags_Tags_TagId",
                    column: x => x.TagId,
                    principalTable: "Tags",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_MoviePlaybackActors_ActorId",
            table: "MoviePlaybackActors",
            column: "ActorId");

        migrationBuilder.CreateIndex(
            name: "IX_MoviePlaybackTags_TagId",
            table: "MoviePlaybackTags",
            column: "TagId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "MoviePlaybackActors");

        migrationBuilder.DropTable(
            name: "MoviePlaybackTags");

        migrationBuilder.DropColumn(
            name: "ClipDetailsKept",
            table: "MoviePlaybacks");

        migrationBuilder.DropColumn(
            name: "MovieDirector",
            table: "MoviePlaybacks");

        migrationBuilder.DropColumn(
            name: "MovieIsVr",
            table: "MoviePlaybacks");

        migrationBuilder.DropColumn(
            name: "MovieLabel",
            table: "MoviePlaybacks");

        migrationBuilder.DropColumn(
            name: "MovieReleaseYear",
            table: "MoviePlaybacks");

        migrationBuilder.DropColumn(
            name: "MovieSeries",
            table: "MoviePlaybacks");

        migrationBuilder.DropColumn(
            name: "MovieStudio",
            table: "MoviePlaybacks");
    }
}
