using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Javbuddy.Migrations.Sqlite;

/// <inheritdoc />
public partial class _20261230110939_AddMovieReleaseChecks : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "SearchWantedMovies",
            table: "ProwlarrSettings",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateTable(
            name: "MovieReleaseChecks",
            columns: table => new
            {
                MovieId = table.Column<int>(type: "INTEGER", nullable: false),
                LastSearchedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                LastTriedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                NothingFoundSince = table.Column<DateTime>(type: "TEXT", nullable: true),
                FirstFoundAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                ReleaseCount = table.Column<int>(type: "INTEGER", nullable: false),
                BestSeeders = table.Column<int>(type: "INTEGER", nullable: false),
                IsNew = table.Column<bool>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_MovieReleaseChecks", x => x.MovieId);
                table.ForeignKey(
                    name: "FK_MovieReleaseChecks_Movies_MovieId",
                    column: x => x.MovieId,
                    principalTable: "Movies",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "MovieReleaseChecks");

        migrationBuilder.DropColumn(
            name: "SearchWantedMovies",
            table: "ProwlarrSettings");
    }
}
