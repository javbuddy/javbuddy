using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Javbuddy.Migrations.Sqlite;

/// <inheritdoc />
public partial class _20261026175136_CodeColumnsNoCase : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // The NOCASE unique indexes rebuilt below would fail on rows whose codes differ only by case (image cache keys
        // use the un-normalized route value), and Migrate() would then throw at startup. Both tables are disposable
        // cache/candidate data, so each later case-duplicate is dropped and the first row is kept.
        // Grouped rather than a correlated EXISTS: the existing (binary) index can't serve a NOCASE comparison, so the
        // correlated form compared every row with every earlier one and took minutes on a cache of ~100k rows.
        migrationBuilder.Sql("""
            DELETE FROM "CachedImages" WHERE "Id" NOT IN (SELECT MIN("Id") FROM "CachedImages"
                GROUP BY "Code" COLLATE NOCASE, "Role", "Index", "Variant");
            """);
        migrationBuilder.Sql("""
            DELETE FROM "DiscoveredMovieCandidates" WHERE "Id" NOT IN (SELECT MIN("Id") FROM "DiscoveredMovieCandidates"
                GROUP BY "Code" COLLATE NOCASE);
            """);

        migrationBuilder.AlterColumn<string>(
            name: "MovieCode",
            table: "TorrentDownloads",
            type: "TEXT",
            maxLength: 50,
            nullable: false,
            collation: "NOCASE",
            oldClrType: typeof(string),
            oldType: "TEXT",
            oldMaxLength: 50);

        migrationBuilder.AlterColumn<string>(
            name: "Code",
            table: "DiscoveredMovieCandidates",
            type: "TEXT",
            maxLength: 50,
            nullable: false,
            collation: "NOCASE",
            oldClrType: typeof(string),
            oldType: "TEXT",
            oldMaxLength: 50);

        migrationBuilder.AlterColumn<string>(
            name: "Code",
            table: "CachedImages",
            type: "TEXT",
            maxLength: 50,
            nullable: false,
            collation: "NOCASE",
            oldClrType: typeof(string),
            oldType: "TEXT",
            oldMaxLength: 50);

        migrationBuilder.AlterColumn<string>(
            name: "SourceMovieCode",
            table: "ActorImages",
            type: "TEXT",
            maxLength: 50,
            nullable: false,
            collation: "NOCASE",
            oldClrType: typeof(string),
            oldType: "TEXT",
            oldMaxLength: 50);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumn<string>(
            name: "MovieCode",
            table: "TorrentDownloads",
            type: "TEXT",
            maxLength: 50,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "TEXT",
            oldMaxLength: 50,
            oldCollation: "NOCASE");

        migrationBuilder.AlterColumn<string>(
            name: "Code",
            table: "DiscoveredMovieCandidates",
            type: "TEXT",
            maxLength: 50,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "TEXT",
            oldMaxLength: 50,
            oldCollation: "NOCASE");

        migrationBuilder.AlterColumn<string>(
            name: "Code",
            table: "CachedImages",
            type: "TEXT",
            maxLength: 50,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "TEXT",
            oldMaxLength: 50,
            oldCollation: "NOCASE");

        migrationBuilder.AlterColumn<string>(
            name: "SourceMovieCode",
            table: "ActorImages",
            type: "TEXT",
            maxLength: 50,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "TEXT",
            oldMaxLength: 50,
            oldCollation: "NOCASE");
    }
}
