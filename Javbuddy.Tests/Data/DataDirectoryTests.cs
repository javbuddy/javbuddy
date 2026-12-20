using Javbuddy.Data;
using Javbuddy.Services.Backups;
using Javbuddy.Services.R18Dev;
using Microsoft.Extensions.Configuration;

namespace Javbuddy.Tests.Data;

public class DataDirectoryTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "javbuddy-datadir");

    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value)).Build();

    private static (string, string)[] Postgres(params (string, string)[] more) =>
        [("Database:Provider", "Postgres"), ("ConnectionStrings:Default", "Host=db;Database=javbuddy"), .. more];

    [Fact]
    public void Sqlite_UsesTheDatabaseFilesFolder_AndIgnoresDataPath()
    {
        var config = Config(("ConnectionStrings:Default", "Data Source=sub/app.db"), ("Data:Path", "/elsewhere"));

        Assert.Equal(Path.Combine(Root, "sub", "app.db"), DataDirectory.SqliteDatabasePath(config, Root));
        Assert.Equal(Path.Combine(Root, "sub"), DataDirectory.Resolve(config, Root));
    }

    [Fact]
    public void Postgres_HasNoDatabaseFile_AndUsesDataPath()
    {
        var absolute = Path.Combine(Root, "data");

        Assert.Null(DataDirectory.SqliteDatabasePath(Config(Postgres()), Root));
        Assert.Equal(absolute, DataDirectory.Resolve(Config(Postgres(("Data:Path", absolute))), "/ignored"));
        Assert.Equal(Path.Combine(Root, "rel"), DataDirectory.Resolve(Config(Postgres(("Data:Path", "rel"))), Root));
        // Unset: the base folder (the working directory in the app).
        Assert.Equal(Path.GetFullPath(Root), DataDirectory.Resolve(Config(Postgres()), Root));
    }

    [Fact]
    public void R18DevDump_IsASiblingOfTheSqliteFile_OrInTheDataFolderOnPostgres()
    {
        var sqliteFile = Path.Combine(Root, "Javbuddy.db");
        var dataFolder = Path.Combine(Root, "data");

        Assert.Equal(Path.Combine(Root, "Javbuddy.r18dev.db"), R18DevDumpPaths.GetDbPath(Config(("ConnectionStrings:Default", $"Data Source={sqliteFile}"))));
        Assert.Equal(Path.Combine(dataFolder, "Javbuddy.r18dev.db"), R18DevDumpPaths.GetDbPath(Config(Postgres(("Data:Path", dataFolder)))));
    }

    [Fact]
    public void BackupLocation_OnPostgres_DefaultsToTheDataFolder_AndKeepsTheConnection()
    {
        var dataFolder = Path.Combine(Root, "data");

        var location = BackupLocation.Resolve(Config(Postgres(("Data:Path", dataFolder))));

        Assert.Equal(Path.Combine(dataFolder, "backups"), location.Folder);
        Assert.Equal("", location.DatabasePath);
        Assert.Equal("Host=db;Database=javbuddy", location.ConnectionString);
        Assert.Equal(DatabaseProvider.Postgres, location.Provider);

        var configured = Path.Combine(Root, "my-backups");
        Assert.Equal(configured, BackupLocation.Resolve(Config(Postgres(("Data:Path", dataFolder), ("Backup:Path", configured)))).Folder);
    }
}
