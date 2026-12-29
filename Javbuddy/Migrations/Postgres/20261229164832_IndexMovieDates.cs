using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Javbuddy.Migrations.Postgres;

/// <inheritdoc />
public partial class _20261229164832_IndexMovieDates : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Movies_DateAdded",
            table: "Movies");

        migrationBuilder.CreateIndex(
            name: "IX_Movies_DateAdded_Id",
            table: "Movies",
            columns: new[] { "DateAdded", "Id" },
            descending: new[] { true, false });

        migrationBuilder.CreateIndex(
            name: "IX_Movies_MetaReleaseDate_Id",
            table: "Movies",
            columns: new[] { "MetaReleaseDate", "Id" },
            descending: new[] { true, false })
            .Annotation("Npgsql:IndexNullSortOrder", new[] { NullSortOrder.NullsLast, NullSortOrder.NullsLast });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Movies_DateAdded_Id",
            table: "Movies");

        migrationBuilder.DropIndex(
            name: "IX_Movies_MetaReleaseDate_Id",
            table: "Movies");

        migrationBuilder.CreateIndex(
            name: "IX_Movies_DateAdded",
            table: "Movies",
            column: "DateAdded");
    }
}
