using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Javbuddy.Migrations.Sqlite;

/// <inheritdoc />
public partial class _20261206182712_AddApexGrouping : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "GroupLeaderId",
            table: "MovieApexes",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "GroupWithPrevious",
            table: "MovieApexes",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateIndex(
            name: "IX_MovieApexes_GroupLeaderId",
            table: "MovieApexes",
            column: "GroupLeaderId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_MovieApexes_GroupLeaderId",
            table: "MovieApexes");

        migrationBuilder.DropColumn(
            name: "GroupLeaderId",
            table: "MovieApexes");

        migrationBuilder.DropColumn(
            name: "GroupWithPrevious",
            table: "MovieApexes");
    }
}
