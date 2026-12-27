using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Javbuddy.Migrations.Postgres;

/// <inheritdoc />
public partial class _20261227142610_KeepPlaybacksOfDeletedMovies : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_MoviePlaybacks_Movies_MovieId",
            table: "MoviePlaybacks");

        migrationBuilder.AlterColumn<int>(
            name: "MovieId",
            table: "MoviePlaybacks",
            type: "integer",
            nullable: true,
            oldClrType: typeof(int),
            oldType: "integer");

        migrationBuilder.AddForeignKey(
            name: "FK_MoviePlaybacks_Movies_MovieId",
            table: "MoviePlaybacks",
            column: "MovieId",
            principalTable: "Movies",
            principalColumn: "Id",
            onDelete: ReferentialAction.SetNull);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_MoviePlaybacks_Movies_MovieId",
            table: "MoviePlaybacks");

        // Before this version a movie's history went with it.
        migrationBuilder.Sql("""DELETE FROM "MoviePlaybacks" WHERE "MovieId" IS NULL;""");

        migrationBuilder.AlterColumn<int>(
            name: "MovieId",
            table: "MoviePlaybacks",
            type: "integer",
            nullable: false,
            defaultValue: 0,
            oldClrType: typeof(int),
            oldType: "integer",
            oldNullable: true);

        migrationBuilder.AddForeignKey(
            name: "FK_MoviePlaybacks_Movies_MovieId",
            table: "MoviePlaybacks",
            column: "MovieId",
            principalTable: "Movies",
            principalColumn: "Id",
            onDelete: ReferentialAction.Cascade);
    }
}
