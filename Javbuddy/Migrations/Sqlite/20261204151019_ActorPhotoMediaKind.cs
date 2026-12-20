using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Javbuddy.Migrations.Sqlite;

/// <inheritdoc />
public partial class _20261204151019_ActorPhotoMediaKind : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "MediaKind",
            table: "ActorPhotos",
            type: "TEXT",
            maxLength: 20,
            nullable: false,
            // Every photo uploaded before this was a still.
            defaultValue: "Still");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "MediaKind",
            table: "ActorPhotos");
    }
}
