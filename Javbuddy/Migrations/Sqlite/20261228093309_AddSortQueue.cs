using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Javbuddy.Migrations.Sqlite;

/// <inheritdoc />
public partial class _20261228093309_AddSortQueue : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "QueuedSorts",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                TorrentDownloadId = table.Column<int>(type: "INTEGER", nullable: false),
                JavinizerJobId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                Position = table.Column<int>(type: "INTEGER", nullable: false),
                Stage = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                Destination = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                DeleteAfterwards = table.Column<bool>(type: "INTEGER", nullable: false),
                Error = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                KeptReason = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                AddedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                StartedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                FinishedAt = table.Column<DateTime>(type: "TEXT", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_QueuedSorts", x => x.Id);
                table.ForeignKey(
                    name: "FK_QueuedSorts_TorrentDownloads_TorrentDownloadId",
                    column: x => x.TorrentDownloadId,
                    principalTable: "TorrentDownloads",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "TorrentMerges",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                TorrentDownloadId = table.Column<int>(type: "INTEGER", nullable: false),
                OutputPath = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                ChapterName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                MergedSize = table.Column<long>(type: "INTEGER", nullable: true),
                MergedAt = table.Column<DateTime>(type: "TEXT", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_TorrentMerges", x => x.Id);
                table.ForeignKey(
                    name: "FK_TorrentMerges_TorrentDownloads_TorrentDownloadId",
                    column: x => x.TorrentDownloadId,
                    principalTable: "TorrentDownloads",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "TorrentMergeParts",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                TorrentMergeId = table.Column<int>(type: "INTEGER", nullable: false),
                Position = table.Column<int>(type: "INTEGER", nullable: false),
                Path = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                Size = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_TorrentMergeParts", x => x.Id);
                table.ForeignKey(
                    name: "FK_TorrentMergeParts_TorrentMerges_TorrentMergeId",
                    column: x => x.TorrentMergeId,
                    principalTable: "TorrentMerges",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_QueuedSorts_TorrentDownloadId",
            table: "QueuedSorts",
            column: "TorrentDownloadId",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_TorrentMergeParts_TorrentMergeId",
            table: "TorrentMergeParts",
            column: "TorrentMergeId");

        migrationBuilder.CreateIndex(
            name: "IX_TorrentMerges_TorrentDownloadId",
            table: "TorrentMerges",
            column: "TorrentDownloadId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "QueuedSorts");

        migrationBuilder.DropTable(
            name: "TorrentMergeParts");

        migrationBuilder.DropTable(
            name: "TorrentMerges");
    }
}
