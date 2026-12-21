using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Javbuddy.Migrations.Sqlite;

/// <inheritdoc />
public partial class _20261221102614_IndexCachedImageRoleIndex : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_CachedImages_Role_Index_Variant",
            table: "CachedImages",
            columns: new[] { "Role", "Index", "Variant" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_CachedImages_Role_Index_Variant",
            table: "CachedImages");
    }
}
