using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Javbuddy.Migrations.Sqlite;

/// <inheritdoc />
public partial class _20261226181704_AddCompletedSceneRemoval : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "CompletedSceneRemovals",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                MovieId = table.Column<int>(type: "INTEGER", nullable: false),
                OriginalBytes = table.Column<long>(type: "INTEGER", nullable: false),
                NewBytes = table.Column<long>(type: "INTEGER", nullable: false),
                OriginalDurationSeconds = table.Column<double>(type: "REAL", nullable: false),
                NewDurationSeconds = table.Column<double>(type: "REAL", nullable: false),
                RemovedSceneSeconds = table.Column<double>(type: "REAL", nullable: false),
                RemovedScenes = table.Column<int>(type: "INTEGER", nullable: false),
                RemovedHighlights = table.Column<int>(type: "INTEGER", nullable: false),
                RemovedApexes = table.Column<int>(type: "INTEGER", nullable: false),
                RemovedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CompletedSceneRemovals", x => x.Id);
                table.ForeignKey(
                    name: "FK_CompletedSceneRemovals_Movies_MovieId",
                    column: x => x.MovieId,
                    principalTable: "Movies",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_CompletedSceneRemovals_MovieId",
            table: "CompletedSceneRemovals",
            column: "MovieId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "CompletedSceneRemovals");
    }
}
