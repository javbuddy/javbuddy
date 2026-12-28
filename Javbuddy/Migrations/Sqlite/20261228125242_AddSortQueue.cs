using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Javbuddy.Migrations.Sqlite;

/// <inheritdoc />
public partial class _20261228125242_AddSortQueue : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "DeleteWhenSeeded",
            table: "TorrentDownloads",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<bool>(
            name: "DeleteWhenSorted",
            table: "TorrentDownloads",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<double>(
            name: "Ratio",
            table: "TorrentDownloads",
            type: "REAL",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "SeedDays",
            table: "TorrentDownloads",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<double>(
            name: "SeedRatio",
            table: "TorrentDownloads",
            type: "REAL",
            nullable: true);

        migrationBuilder.AddColumn<long>(
            name: "SeedingSeconds",
            table: "TorrentDownloads",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "SortByHand",
            table: "TorrentDownloads",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<string>(
            name: "TrackerHost",
            table: "TorrentDownloads",
            type: "TEXT",
            maxLength: 255,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "AutomaticSortSettings",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                PrepareFinished = table.Column<bool>(type: "INTEGER", nullable: false),
                SortWhenReady = table.Column<bool>(type: "INTEGER", nullable: false),
                Destination = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                OnlyMissingMovies = table.Column<bool>(type: "INTEGER", nullable: false),
                DeleteAfterSorting = table.Column<bool>(type: "INTEGER", nullable: false),
                ExcludedIndexers = table.Column<string>(type: "TEXT", nullable: false),
                SeedRules = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_AutomaticSortSettings", x => x.Id));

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
            name: "TorrentDownloadMovies",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                TorrentDownloadId = table.Column<int>(type: "INTEGER", nullable: false),
                MovieId = table.Column<int>(type: "INTEGER", nullable: true),
                MovieCode = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                Files = table.Column<string>(type: "TEXT", nullable: false),
                LeftOut = table.Column<bool>(type: "INTEGER", nullable: false),
                SortedAt = table.Column<DateTime>(type: "TEXT", nullable: true)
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
                Id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                TorrentDownloadId = table.Column<int>(type: "INTEGER", nullable: false),
                OutputPath = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                ChapterName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                Later = table.Column<bool>(type: "INTEGER", nullable: false),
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
