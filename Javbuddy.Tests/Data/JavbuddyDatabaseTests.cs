using Javbuddy.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Javbuddy.Tests.Data;

public class JavbuddyDatabaseTests
{
    [Fact]
    public async Task MigratingANewSqliteDatabase_LogsNoWarnings()
    {
        // #685: six "cannot be executed in a transaction" warnings (event 20410) were the first thing a new user saw.
        await using var keepOpen = new SqliteConnection($"Data Source=new-{Guid.NewGuid():N};Mode=Memory;Cache=Shared");
        await keepOpen.OpenAsync();
        var warnings = new List<string>();
        var options = new DbContextOptionsBuilder<AppDbContext>();
        JavbuddyDatabase.Configure(options, DatabaseProvider.Sqlite, keepOpen.ConnectionString)
            .LogTo(warnings.Add, LogLevel.Warning);

        await using (var db = new AppDbContext(options.Options)) await db.Database.MigrateAsync();

        Assert.Empty(warnings);
    }
}
