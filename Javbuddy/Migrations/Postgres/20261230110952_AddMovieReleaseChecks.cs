using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Javbuddy.Migrations.Postgres;

/// <inheritdoc />
public partial class _20261230110952_AddMovieReleaseChecks : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "SearchWantedMovies",
            table: "ProwlarrSettings",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateTable(
            name: "MovieReleaseChecks",
            columns: table => new
            {
                MovieId = table.Column<int>(type: "integer", nullable: false),
                LastSearchedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                LastTriedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                NothingFoundSince = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                FirstFoundAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                ReleaseCount = table.Column<int>(type: "integer", nullable: false),
                BestSeeders = table.Column<int>(type: "integer", nullable: false),
                IsNew = table.Column<bool>(type: "boolean", nullable: false)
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
