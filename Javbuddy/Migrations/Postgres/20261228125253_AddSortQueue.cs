using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Javbuddy.Migrations.Postgres;

/// <inheritdoc />
public partial class _20261228125253_AddSortQueue : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "DeleteWhenSeeded",
            table: "TorrentDownloads",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<bool>(
            name: "DeleteWhenSorted",
            table: "TorrentDownloads",
            type: "boolean",
            nullable: true);

        migrationBuilder.AddColumn<double>(
            name: "Ratio",
            table: "TorrentDownloads",
            type: "double precision",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "SeedDays",
            table: "TorrentDownloads",
            type: "integer",
            nullable: true);

        migrationBuilder.AddColumn<double>(
            name: "SeedRatio",
            table: "TorrentDownloads",
            type: "double precision",
            nullable: true);

        migrationBuilder.AddColumn<long>(
            name: "SeedingSeconds",
            table: "TorrentDownloads",
            type: "bigint",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "SortByHand",
            table: "TorrentDownloads",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<string>(
            name: "TrackerHost",
            table: "TorrentDownloads",
            type: "text",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "AutomaticSortSettings",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                PrepareFinished = table.Column<bool>(type: "boolean", nullable: false),
                SortWhenReady = table.Column<bool>(type: "boolean", nullable: false),
                Destination = table.Column<string>(type: "text", nullable: true),
                OnlyMissingMovies = table.Column<bool>(type: "boolean", nullable: false),
                DeleteAfterSorting = table.Column<bool>(type: "boolean", nullable: false),
                ExcludedIndexers = table.Column<string>(type: "text", nullable: false),
                SeedRules = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_AutomaticSortSettings", x => x.Id));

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
            name: "TorrentDownloadMovies",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                TorrentDownloadId = table.Column<int>(type: "integer", nullable: false),
                MovieId = table.Column<int>(type: "integer", nullable: true),
                MovieCode = table.Column<string>(type: "text", nullable: false),
                Files = table.Column<string>(type: "text", nullable: false),
                LeftOut = table.Column<bool>(type: "boolean", nullable: false),
                SortedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_TorrentDownloadMovies", x => x.Id);
                table.ForeignKey(
                    name: "FK_TorrentDownloadMovies_Movies_MovieId",
                    column: x => x.MovieId,
                    principalTable: "Movies",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "FK_TorrentDownloadMovies_TorrentDownloads_TorrentDownloadId",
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
                Later = table.Column<bool>(type: "boolean", nullable: false),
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
            name: "IX_TorrentDownloadMovies_MovieId",
            table: "TorrentDownloadMovies",
            column: "MovieId");

        migrationBuilder.CreateIndex(
            name: "IX_TorrentDownloadMovies_TorrentDownloadId",
            table: "TorrentDownloadMovies",
            column: "TorrentDownloadId");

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
            name: "AutomaticSortSettings");

        migrationBuilder.DropTable(
            name: "QueuedSorts");

        migrationBuilder.DropTable(
            name: "TorrentDownloadMovies");

        migrationBuilder.DropTable(
            name: "TorrentMergeParts");

        migrationBuilder.DropTable(
            name: "TorrentMerges");

        migrationBuilder.DropColumn(
            name: "DeleteWhenSeeded",
            table: "TorrentDownloads");

        migrationBuilder.DropColumn(
            name: "DeleteWhenSorted",
            table: "TorrentDownloads");

        migrationBuilder.DropColumn(
            name: "Ratio",
            table: "TorrentDownloads");

        migrationBuilder.DropColumn(
            name: "SeedDays",
            table: "TorrentDownloads");

        migrationBuilder.DropColumn(
            name: "SeedRatio",
            table: "TorrentDownloads");

        migrationBuilder.DropColumn(
            name: "SeedingSeconds",
            table: "TorrentDownloads");

        migrationBuilder.DropColumn(
            name: "SortByHand",
            table: "TorrentDownloads");

        migrationBuilder.DropColumn(
            name: "TrackerHost",
            table: "TorrentDownloads");
    }
}
