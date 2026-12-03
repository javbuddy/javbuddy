using Javbuddy.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Javbuddy.Tests.Data;

/// <summary>The QBittorrentApiKey migration replaces the stored username and password with an empty API key: an
/// existing database keeps its base URL, external URL and category, and no old credential ends up in the key.</summary>
public sealed class QBittorrentApiKeyMigrationTests : IDisposable
{
    private const string PreviousMigration = "20261123163437_AddTagPropagation";

    private readonly SqliteConnection connection = new("Data Source=:memory:;Foreign Keys=True");

    public QBittorrentApiKeyMigrationTests() => connection.Open();

    public void Dispose() => connection.Dispose();

    [Fact]
    public async Task Upgrade_KeepsUrlsAndCategory_DropsTheCredentials_AndLeavesTheApiKeyEmpty()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        await using (var db = new AppDbContext(options))
        {
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync(PreviousMigration);

            await using var insert = connection.CreateCommand();
            insert.CommandText = """
                INSERT INTO "QBittorrentSettings" ("Id", "BaseUrl", "ExternalUrl", "Username", "Password", "Category")
                VALUES (1, 'http://qbittorrent:8080', 'https://torrent.example', 'old-user', 'old-pass', 'jav')
                """;
            await insert.ExecuteNonQueryAsync();

            await migrator.MigrateAsync();
        }

        await using (var db = new AppDbContext(options))
        {
            var row = await db.QBittorrentSettings.SingleAsync();
            Assert.Equal(1, row.Id);
            Assert.Equal("http://qbittorrent:8080", row.BaseUrl);
            Assert.Equal("https://torrent.example", row.ExternalUrl);
            Assert.Equal("jav", row.Category);
            Assert.Null(row.ApiKey);
        }

        Assert.Equal(["ApiKey", "BaseUrl", "Category", "ExternalUrl", "Id"], (await ColumnsAsync("QBittorrentSettings")).Order());
    }

    private async Task<List<string>> ColumnsAsync(string table)
    {
        var columns = new List<string>();
        await using var info = connection.CreateCommand();
        info.CommandText = $"""PRAGMA table_info("{table}")""";
        await using var reader = await info.ExecuteReaderAsync();
        while (await reader.ReadAsync()) columns.Add(reader.GetString(1));
        return columns;
    }
}
