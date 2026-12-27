using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Javbuddy.Migrations.Sqlite;

/// <inheritdoc />
public partial class _20261227124211_KeepPlaybacksOfDeletedMovies : Migration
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
            type: "INTEGER",
            nullable: true,
            oldClrType: typeof(int),
            oldType: "INTEGER");

        migrationBuilder.AddColumn<string>(
            name: "MovieCode",
            table: "MoviePlaybacks",
            type: "TEXT",
            nullable: false,
            defaultValue: "",
            collation: "NOCASE");

        migrationBuilder.AddColumn<double>(
            name: "MovieSeconds",
            table: "MoviePlaybacks",
            type: "REAL",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "MovieTitle",
            table: "MoviePlaybacks",
            type: "TEXT",
            nullable: true);

        migrationBuilder.Sql(
            """
            UPDATE "MoviePlaybacks" SET
                "MovieCode" = (SELECT "Code" FROM "Movies" WHERE "Movies"."Id" = "MoviePlaybacks"."MovieId"),
                "MovieTitle" = (SELECT COALESCE("MetaTitle", "Title") FROM "Movies" WHERE "Movies"."Id" = "MoviePlaybacks"."MovieId"),
                "MovieSeconds" = (SELECT "MediaDurationSeconds" FROM "Movies" WHERE "Movies"."Id" = "MoviePlaybacks"."MovieId");
            """);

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

        migrationBuilder.DropColumn(
            name: "MovieCode",
            table: "MoviePlaybacks");

        migrationBuilder.DropColumn(
            name: "MovieSeconds",
            table: "MoviePlaybacks");

        migrationBuilder.DropColumn(
            name: "MovieTitle",
            table: "MoviePlaybacks");

        migrationBuilder.AlterColumn<int>(
            name: "MovieId",
            table: "MoviePlaybacks",
            type: "INTEGER",
            nullable: false,
            defaultValue: 0,
            oldClrType: typeof(int),
            oldType: "INTEGER",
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
