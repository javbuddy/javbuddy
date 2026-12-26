using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Javbuddy.Migrations.Postgres;

/// <inheritdoc />
public partial class _20261228093311_AddSortQueue : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "QueuedSorts",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                TorrentDownloadId = table.Column<int>(type: "integer", nullable: false),
                JavinizerJobId = table.Column<string>(type: "text", nullable: false),
                Position = table.Column<int>(type: "integer", nullable: false),
                Stage = table.Column<string>(type: "text", nullable: false),
                Destination = table.Column<string>(type: "text", nullable: false),
                DeleteAfterwards = table.Column<bool>(type: "boolean", nullable: false),
                Error = table.Column<string>(type: "text", nullable: true),
                KeptReason = table.Column<string>(type: "text", nullable: true),
                AddedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                StartedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                FinishedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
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
                Id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                TorrentDownloadId = table.Column<int>(type: "integer", nullable: false),
                OutputPath = table.Column<string>(type: "text", nullable: false),
                ChapterName = table.Column<string>(type: "text", nullable: false),
                MergedSize = table.Column<long>(type: "bigint", nullable: true),
                MergedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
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
                Id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                TorrentMergeId = table.Column<int>(type: "integer", nullable: false),
                Position = table.Column<int>(type: "integer", nullable: false),
                Path = table.Column<string>(type: "text", nullable: false),
                Size = table.Column<long>(type: "bigint", nullable: false)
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
