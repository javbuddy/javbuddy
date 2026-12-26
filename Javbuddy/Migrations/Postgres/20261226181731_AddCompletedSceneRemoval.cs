using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Javbuddy.Migrations.Postgres;

/// <inheritdoc />
public partial class _20261226181731_AddCompletedSceneRemoval : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "CompletedSceneRemovals",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                MovieId = table.Column<int>(type: "integer", nullable: false),
                OriginalBytes = table.Column<long>(type: "bigint", nullable: false),
                NewBytes = table.Column<long>(type: "bigint", nullable: false),
                OriginalDurationSeconds = table.Column<double>(type: "double precision", nullable: false),
                NewDurationSeconds = table.Column<double>(type: "double precision", nullable: false),
                RemovedSceneSeconds = table.Column<double>(type: "double precision", nullable: false),
                RemovedScenes = table.Column<int>(type: "integer", nullable: false),
                RemovedHighlights = table.Column<int>(type: "integer", nullable: false),
                RemovedApexes = table.Column<int>(type: "integer", nullable: false),
                RemovedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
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
