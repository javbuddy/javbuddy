using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Javbuddy.Migrations.Sqlite;

/// <inheritdoc />
public partial class _20261222191433_DropTorrentDownloadSourceUrl : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Not DropColumn: on SQLite EF Core drops a column by rebuilding the table, which sets its AUTOINCREMENT counter back
        // to the highest id left, so the ids of deleted downloads would be given out again.
        migrationBuilder.Sql("""ALTER TABLE "TorrentDownloads" DROP COLUMN "SourceUrl";""");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "SourceUrl",
            table: "TorrentDownloads",
            type: "TEXT",
            maxLength: 2000,
            nullable: true);
    }
}
