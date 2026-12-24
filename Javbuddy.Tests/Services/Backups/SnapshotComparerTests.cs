using Javbuddy.Services.Backups;
using Microsoft.Data.Sqlite;

namespace Javbuddy.Tests.Services.Backups;

public sealed class SnapshotComparerTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("javbuddy-compare-");

    [Fact]
    public async Task HoldSameDataAsync_OnlyARowAddedAndDeletedAgain_IsTheSame()
    {
        var before = Create();
        var after = Copy(before);
        Execute(after, "INSERT INTO Lock VALUES (1, '2026-12-24 08:00:00');");
        Execute(after, "DELETE FROM Lock;");

        Assert.NotEqual(await File.ReadAllBytesAsync(before), await File.ReadAllBytesAsync(after));
        Assert.True(await SameAsync(before, after));
    }

    [Theory]
    [InlineData("INSERT INTO Lock VALUES (1, '2026-12-24 08:00:00');")]
    [InlineData("UPDATE Data SET Value = 'Changed' WHERE Id = 500;")]
    [InlineData("DELETE FROM Data WHERE Id = 500;")]
    [InlineData("DELETE FROM Data;")]
    [InlineData("INSERT INTO Data (Value) VALUES ('Added');")]
    [InlineData("CREATE INDEX IX_Data ON Data (Value);")]
    [InlineData("ALTER TABLE Data ADD COLUMN Extra TEXT;")]
    [InlineData("PRAGMA user_version = 5;")]
    public async Task HoldSameDataAsync_AnyOtherChange_IsDifferent(string change)
    {
        var before = Create();
        var after = Copy(before);
        Execute(after, change);

        Assert.False(await SameAsync(before, after));
        Assert.False(await SameAsync(after, before));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(50)]
    [InlineData(4096)]
    [InlineData(6000)]
    public async Task HoldSameDataAsync_CutShort_IsDifferent(int length)
    {
        var whole = Create();
        var cut = Copy(whole);
        using (var file = new FileStream(cut, FileMode.Open))
        {
            file.SetLength(length);
        }

        Assert.False(await SameAsync(whole, cut));
        Assert.False(await SameAsync(cut, whole));
        // Not even as two copies of the same broken file.
        if (length != 4096) Assert.False(await SameAsync(cut, Copy(cut)));
    }

    private string Create()
    {
        var path = Path.Combine(root.FullName, $"{Guid.NewGuid():N}.db");
        Execute(path, """
            CREATE TABLE Lock (Id INTEGER PRIMARY KEY, Timestamp TEXT NOT NULL);
            CREATE TABLE Data (Id INTEGER PRIMARY KEY AUTOINCREMENT, Value TEXT NOT NULL);
            WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 1000)
            INSERT INTO Data (Value) SELECT 'Value ' || i FROM n;
            """);
        return path;
    }

    private string Copy(string path)
    {
        var copy = Path.Combine(root.FullName, $"{Guid.NewGuid():N}.db");
        File.Copy(path, copy);
        return copy;
    }

    private static void Execute(string path, string sql)
    {
        using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static async Task<bool> SameAsync(string first, string second)
    {
        await using var a = File.OpenRead(first);
        await using var b = File.OpenRead(second);
        return await SnapshotComparer.HoldSameDataAsync(a, b, CancellationToken.None);
    }

    public void Dispose() => root.Delete(recursive: true);
}
