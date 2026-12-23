using System.Data.Common;
using System.Globalization;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Tests.TestSupport;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Javbuddy.Tests.Data;

public class DatabaseCopierTests
{
    [Fact]
    public void TablesInInsertOrder_CoversEveryTable_EachAfterTheTablesItReferences()
    {
        using var db = new SqliteDesignTimeDbContextFactory().CreateDbContext([]);

        var order = DatabaseCopier.TablesInInsertOrder(db.Model);

        Assert.Equal(db.Model.GetEntityTypes().Count(), order.Count);
        var position = order.Select((e, i) => (e, i)).ToDictionary(x => x.e, x => x.i);
        foreach (var entityType in order)
        {
            foreach (var fk in entityType.GetForeignKeys().Where(fk => fk.PrincipalEntityType != entityType))
            {
                Assert.True(position[fk.PrincipalEntityType] < position[entityType],
                    $"{entityType.DisplayName()} is copied before {fk.PrincipalEntityType.DisplayName()}, which it references.");
            }
        }
    }

    [Fact]
    public async Task CopyAll_CopiesEveryRowWithItsKey_ParentTagsBeforeTheirSubtags()
    {
        using var source = new TestDbContextFactory();
        using var target = new TestDbContextFactory();
        await SeedAsync(source);

        await using (var from = source.CreateDbContext())
        await using (var to = target.CreateDbContext())
        {
            var copied = await DatabaseCopier.CopyAllAsync(from, to);
            // The seeded rows plus the default DeoVR groups every new database starts with.
            Assert.Equal(9 + await from.DeoVrGroups.CountAsync(), copied);
        }

        await using var read = target.CreateDbContext();
        await AssertSeededAsync(read);
    }

    [Fact]
    public async Task CopyAll_IntoTheBackupsSqliteContext_StoresExactlyWhatEfCoresOwnInsertsDo_InEveryTableAndColumn()
    {
        using var source = new TestDbContextFactory();
        await using (var db = source.CreateDbContext())
        {
            // More rows than one save copies.
            await FillEveryTableAsync(db, rows: 60);
        }
        using var expected = SqliteFactory();
        using var actual = SqliteFactory();

        await using (var from = source.CreateDbContext())
        await using (var plain = expected.CreateDbContext())
        await using (var reusing = OlderSchema.Current.OpenSqlite(actual.ConnectionString))
        await using (var transaction = await reusing.Database.BeginTransactionAsync())
        {
            var rows = await DatabaseCopier.CopyAllAsync(from, plain);
            Assert.Equal(rows, await DatabaseCopier.CopyAllAsync(from, reusing));
            await transaction.CommitAsync();
        }

        var tables = DatabaseCopier.TablesInInsertOrder(expected.CreateDbContext().Model).Select(t => t.GetTableName()!).ToList();
        foreach (var table in tables)
        {
            var stored = ReadStored(expected.ConnectionString, table);
            Assert.True(stored.Count >= 60, $"{table} holds {stored.Count} rows.");
            Assert.Equal(stored, ReadStored(actual.ConnectionString, table));
        }
    }

    [Fact]
    public async Task TheBackupsSqliteContext_StillGeneratesKeysUpdatesAndDeletes()
    {
        using var target = SqliteFactory();
        int generated;
        await using (var db = OlderSchema.Current.OpenSqlite(target.ConnectionString))
        {
            var kept = new Tag { Name = "Kept" };
            db.Tags.AddRange(new Tag { Id = 40, Name = "With key" }, kept);
            await db.SaveChangesAsync();
            generated = kept.Id;
            kept.Name = "Renamed";
            db.Tags.Remove(db.Tags.Local.Single(t => t.Id == 40));
            db.Tags.Add(new Tag { Id = 50, Name = "Added later" });
            await db.SaveChangesAsync();
        }

        await using var read = target.CreateDbContext();
        Assert.Equal([(generated, "Renamed"), (50, "Added later")], (await read.Tags.OrderBy(t => t.Id).ToListAsync()).Select(t => (t.Id, t.Name)));
    }

    [Fact]
    public async Task CopyAll_IntoTheBackupsSqliteContext_LeavesNothingWhenItFailsOrIsCanceled()
    {
        using var source = SqliteFactory();
        await using (var db = source.CreateDbContext())
        {
            db.Movies.AddRange(Enumerable.Range(1, 120).Select(i => new Movie { Code = $"ABC-{i:D3}" }));
            await db.SaveChangesAsync();
            // SQLite stores a reference to a missing row while its foreign keys are off, and refuses it in the copy.
            await db.Database.OpenConnectionAsync();
            await db.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = OFF");
            db.MovieTags.Add(new MovieTag { MovieId = 1, TagId = 999 });
            await db.SaveChangesAsync();
        }
        using var target = SqliteFactory();

        await using (var from = source.CreateDbContext())
        await using (var to = OlderSchema.Current.OpenSqlite(target.ConnectionString))
        await using (await to.Database.BeginTransactionAsync())
        {
            var ex = await Assert.ThrowsAsync<DbUpdateException>(() => DatabaseCopier.CopyAllAsync(from, to));
            Assert.IsType<MovieTag>(Assert.Single(ex.Entries).Entity);
        }
        using var cancel = new CancellationTokenSource();
        await using (var from = source.CreateDbContext())
        await using (var to = OlderSchema.Current.OpenSqlite(target.ConnectionString))
        await using (await to.Database.BeginTransactionAsync())
        {
            // Raised after each save, so part of the movies are written by then.
            to.SavedChanges += (_, _) => cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DatabaseCopier.CopyAllAsync(from, to, cancel.Token));
        }

        await using var read = target.CreateDbContext();
        Assert.Equal(0, await read.Movies.CountAsync());
        Assert.NotEqual(0, await read.DeoVrGroups.CountAsync());
    }

    [Fact]
    public async Task CopyAll_ThrowsWhenAnInsertDidNotReachTheTarget()
    {
        using var source = SqliteFactory();
        await using (var db = source.CreateDbContext())
        {
            db.Tags.AddRange(new Tag { Name = "One" }, new Tag { Name = "Two" });
            await db.SaveChangesAsync();
        }
        using var target = SqliteFactory();
        var options = JavbuddyDatabase.Configure(new DbContextOptionsBuilder<AppDbContext>(), DatabaseProvider.Sqlite, target.ConnectionString)
            .AddInterceptors(new LoseOneInsert());

        await using var from = source.CreateDbContext();
        await using var to = new AppDbContext(((DbContextOptionsBuilder<AppDbContext>)options).Options);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseCopier.CopyAllAsync(from, to));

        Assert.Equal("Copied 2 rows of Tag, but the target holds 1.", ex.Message);
    }

    /// <summary>Runs something else in place of the first insert, which EF Core doesn't notice.</summary>
    private sealed class LoseOneInsert : DbCommandInterceptor
    {
        private bool lost;

        public override DbCommand CommandInitialized(CommandEndEventData eventData, DbCommand result)
        {
            if (!lost && result.CommandText.StartsWith("INSERT INTO \"Tags\"", StringComparison.Ordinal))
            {
                lost = true;
                result.CommandText = "SELECT 1";
            }
            return result;
        }
    }

    /// <summary>Adds <paramref name="rows"/> rows to every table, with a value in every column of the odd ones and NULL
    /// wherever the even ones may have it. Row n refers to row n of another table, and to row n + 1 of its own.</summary>
    private static async Task FillEveryTableAsync(AppDbContext db, int rows)
    {
        // Above any row a migration seeds.
        const int firstKey = 1000;
        foreach (var entityType in DatabaseCopier.TablesInInsertOrder(db.Model))
        {
            for (var row = 0; row < rows; row++)
            {
                var entry = db.Entry(Activator.CreateInstance(entityType.ClrType)!);
                foreach (var property in entityType.GetProperties().Where(p => p.GetBeforeSaveBehavior() == PropertySaveBehavior.Save))
                {
                    entry.Property(property.Name).CurrentValue = ValueFor(property, row, rows);
                }
                entry.State = EntityState.Added;
            }
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
        }

        static object? ValueFor(IProperty property, int row, int count)
        {
            if (property.GetContainingForeignKeys().FirstOrDefault() is { } foreignKey)
            {
                if (property.IsNullable && row % 2 == 0)
                {
                    return null;
                }
                var principal = foreignKey.PrincipalKey.Properties[foreignKey.Properties.ToList().IndexOf(property)];
                var self = foreignKey.PrincipalEntityType == property.DeclaringType;
                return self && row == count - 1 ? null : ValueFor(principal, self ? row + 1 : row, count);
            }
            if (property.IsNullable && row % 2 == 0)
            {
                return null;
            }
            var type = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
            var number = firstKey + row;
            return type switch
            {
                _ when type == typeof(string) => $"{property.Name} {number} 日本語 ' \" é",
                _ when type == typeof(int) => property.IsPrimaryKey() ? number : int.MaxValue - row,
                _ when type == typeof(long) => property.IsPrimaryKey() ? number : long.MaxValue - row,
                _ when type == typeof(double) => 1.0 / 3 + row,
                _ when type == typeof(float) => 0.1f + row,
                _ when type == typeof(decimal) => 0.1m + row,
                _ when type == typeof(bool) => row % 4 == 1,
                _ when type == typeof(DateTime) => new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc).AddMicroseconds(123456 + row),
                _ when type == typeof(DateOnly) => new DateOnly(1999, 12, 31).AddDays(row),
                _ when type == typeof(TimeSpan) => TimeSpan.FromMicroseconds(1234567 + row),
                _ when type == typeof(Guid) => new Guid(number, 1, 2, 3, 4, 5, 6, 7, 8, 9, 255),
                _ when type == typeof(byte[]) => new byte[] { 0, 1, 255, (byte)row },
                _ when type.IsEnum => Enum.GetValues(type).GetValue(row % Enum.GetValues(type).Length),
                _ when type == typeof(List<string>) => new List<string> { $"a {number}", "b ' \"" },
                _ => throw new NotSupportedException($"Give {property.DeclaringType.DisplayName()}.{property.Name} ({type}) a value here."),
            };
        }
    }

    /// <summary>A table's rows as SQLite stores them, with each value's storage type, in a fixed order.</summary>
    private static List<string> ReadStored(string connectionString, string table)
    {
        using var connection = new SqliteConnection(connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT * FROM \"{table}\"";
        using var reader = command.ExecuteReader();
        var rows = new List<string>();
        while (reader.Read())
        {
            rows.Add(string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(i =>
                $"{reader.GetName(i)}:{(reader.IsDBNull(i) ? "NULL" : $"{reader.GetDataTypeName(i)}/{reader.GetValue(i).GetType().Name}={(reader.GetValue(i) is byte[] bytes ? Convert.ToHexString(bytes) : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture))}")}")));
        }
        rows.Sort(StringComparer.Ordinal);
        return rows;
    }

    [PostgresFact]
    public async Task CopyAll_SqliteToPostgresAndBack_RoundTripsTheData()
    {
        using var sqlite = SqliteFactory();
        await SeedAsync(sqlite);
        var postgres = TestPostgres.CreateMigratedDatabase();
        try
        {
            await using (var from = sqlite.CreateDbContext())
            await using (var to = PostgresContext(postgres))
            {
                await DatabaseCopier.CopyAllAsync(from, to);
                await PostgresMaintenance.ResetIdentitySequencesAsync(to.Database, to.Model, default);
            }

            await using (var read = PostgresContext(postgres))
            {
                await AssertSeededAsync(read);
                // SQLite has no DateTime kind; Postgres hands every timestamp back as UTC.
                Assert.Equal(DateTimeKind.Utc, (await read.Movies.FirstAsync()).CreatedAt.Kind);
                // The sequences moved past the copied keys, so a new row doesn't collide with one.
                read.Tags.Add(new Tag { Name = "New" });
                await read.SaveChangesAsync();
            }

            using var back = SqliteFactory();
            await using (var from = PostgresContext(postgres))
            await using (var to = back.CreateDbContext())
            {
                await DatabaseCopier.CopyAllAsync(from, to);
            }
            await using var readBack = back.CreateDbContext();
            await AssertSeededAsync(readBack, extraTags: 1);
        }
        finally
        {
            TestPostgres.Drop(postgres);
        }
    }

    [PostgresFact]
    public async Task ThrowIfIncompatible_NamesANulCharacterPostgresRefuses()
    {
        using var sqlite = SqliteFactory();
        await using (var db = sqlite.CreateDbContext())
        {
            // SQLite stores a NUL in text; Postgres can't.
            db.Movies.Add(new Movie { Code = "NUL-1", Title = "a\0b" });
            db.Tags.Add(new Tag { Name = "Fine" });
            await db.SaveChangesAsync();
        }
        var postgres = TestPostgres.CreateMigratedDatabase();
        try
        {
            await using var from = sqlite.CreateDbContext();
            await using var to = PostgresContext(postgres);
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseCopier.ThrowIfIncompatibleAsync(from, to.Model));
            Assert.Contains("Movies.Title (1 row(s) containing a NUL character)", ex.Message);
        }
        finally
        {
            TestPostgres.Drop(postgres);
        }
    }

    [Fact]
    public async Task FindIncompatibleValues_NamesWhatPostgresWouldRefuse_AndNothingElse()
    {
        using var sqlite = SqliteFactory();
        await using (var db = sqlite.CreateDbContext())
        {
            db.Movies.AddRange(
                // Postgres stores every string unbounded, whatever its max length, so nothing here is too long.
                new Movie { Code = new string('C', 60), Title = new string('T', 310) },
                new Movie { Code = "NUL-1", MetaTitle = "a\0b" });
            // Distinct under SQLite's ASCII-only NOCASE, the same under citext.
            db.Tags.AddRange(new Tag { Name = "Écolière" }, new Tag { Name = "écolière" }, new Tag { Name = "Other" });
            // The single-name index only covers actors without a last name.
            db.Actors.AddRange(
                new Actor { FirstName = "Yūka" }, new Actor { FirstName = "YŪKA" },
                new Actor { FirstName = "Mū", LastName = "Ito" }, new Actor { FirstName = "MŪ", LastName = "Sato" });
            await db.SaveChangesAsync();
            var movieId = await db.Movies.Select(m => m.Id).FirstAsync();
            var drifted = await db.Movies.SingleAsync(m => m.Code == "NUL-1");
            drifted.NfoConflictDetails = new string('d', 5000);
            db.TorrentDownloads.Add(new TorrentDownload { MovieId = movieId, MovieCode = "X", ReleaseTitle = new string('l', 3000) });
            await db.SaveChangesAsync();
            // A reference to a tag that doesn't exist, which SQLite stores while its foreign keys are off.
            await db.Database.OpenConnectionAsync();
            await db.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = OFF");
            db.MovieTags.Add(new MovieTag { MovieId = movieId, TagId = 999 });
            await db.SaveChangesAsync();
        }
        await using var target = new PostgresDesignTimeDbContextFactory().CreateDbContext([]);
        await using var from = sqlite.CreateDbContext();

        var problems = await DatabaseCopier.FindIncompatibleValuesAsync(from, target.Model);

        Assert.Contains("Movies.MetaTitle (1 row(s) containing a NUL character)", problems);
        Assert.Contains(problems, p => p.StartsWith("Tags (Name): 1 row(s) differ", StringComparison.Ordinal) && p.Contains("Écolière / écolière", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("Actors (FirstName): 1 row(s) differ", StringComparison.Ordinal));
        Assert.Contains("MovieTags (TagId): 1 row(s) refer to a Tags row that doesn't exist (999)", problems);
        Assert.Equal(4, problems.Count);
    }

    [Fact]
    public async Task FindIncompatibleValues_AcceptsEveryReferenceThatExists_ALaterParentTagIncluded()
    {
        using var sqlite = SqliteFactory();
        await SeedAsync(sqlite);
        await using var target = new PostgresDesignTimeDbContextFactory().CreateDbContext([]);
        await using var from = sqlite.CreateDbContext();

        Assert.Empty(await DatabaseCopier.FindIncompatibleValuesAsync(from, target.Model));
    }

    [Fact]
    public async Task FindIncompatibleValues_NamesEveryKindOfMissingReference()
    {
        using var sqlite = SqliteFactory();
        await SeedAsync(sqlite);
        await using (var db = sqlite.CreateDbContext())
        {
            var movie = await db.Movies.SingleAsync();
            var actor = await db.Actors.SingleAsync();
            var scene = await db.Scenes.SingleAsync();
            await db.Database.OpenConnectionAsync();
            await db.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = OFF");
            // To the same table, more than one row to one missing key, and to a two-column key of which each half exists.
            db.Tags.AddRange(new Tag { Name = "A", ParentTagId = 777 }, new Tag { Name = "B", ParentTagId = 777 }, new Tag { Name = "C", ParentTagId = 778 });
            var other = new Actor { FirstName = "Rin" };
            db.Actors.Add(other);
            await db.SaveChangesAsync();
            db.SceneActors.Add(new SceneActor { SceneId = scene.Id, MovieId = movie.Id, ActorId = other.Id });
            db.SceneActors.Add(new SceneActor { SceneId = 555, MovieId = movie.Id, ActorId = actor.Id });
            await db.SaveChangesAsync();

            await using var target = new PostgresDesignTimeDbContextFactory().CreateDbContext([]);
            await using var from = sqlite.CreateDbContext();
            Assert.Equal(
                [
                    "SceneActors (MovieId, ActorId): 1 row(s) refer to a MovieActors row that doesn't exist (" + $"{movie.Id}/{other.Id})",
                    "SceneActors (SceneId): 1 row(s) refer to a Scenes row that doesn't exist (555)",
                    "Tags (ParentTagId): 3 row(s) refer to a Tags row that doesn't exist (777, 778)",
                ],
                (await DatabaseCopier.FindIncompatibleValuesAsync(from, target.Model)).Order(StringComparer.Ordinal));
        }
    }

    [PostgresFact]
    public async Task UnspecifiedOrLocalDateTimes_AreStoredAsTheSameUtcInstant()
    {
        var postgres = TestPostgres.CreateMigratedDatabase();
        try
        {
            var unspecified = new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Unspecified);
            var local = new DateTime(2026, 5, 2, 12, 0, 0, DateTimeKind.Local);
            await using (var db = PostgresContext(postgres))
            {
                db.Movies.AddRange(new Movie { Code = "U-1", CreatedAt = unspecified }, new Movie { Code = "L-1", CreatedAt = local });
                await db.SaveChangesAsync();
            }

            await using var read = PostgresContext(postgres);
            Assert.Equal(DateTime.SpecifyKind(unspecified, DateTimeKind.Utc), (await read.Movies.SingleAsync(m => m.Code == "U-1")).CreatedAt);
            Assert.Equal(local.ToUniversalTime(), (await read.Movies.SingleAsync(m => m.Code == "L-1")).CreatedAt);
            // A query parameter goes through the same conversion.
            Assert.Equal(1, await read.Movies.CountAsync(m => m.CreatedAt == unspecified));
        }
        finally
        {
            TestPostgres.Drop(postgres);
        }
    }

    private static async Task SeedAsync(IDbContextFactory<AppDbContext> factory)
    {
        await using var db = factory.CreateDbContext();
        // The subtag is saved first, so it gets the lower key and is read first: the copy still has to insert its parent first.
        var child = new Tag { Name = "Child" };
        db.Tags.Add(child);
        await db.SaveChangesAsync();
        var parent = new Tag { Name = "Parent" };
        db.Tags.Add(parent);
        await db.SaveChangesAsync();
        child.ParentTagId = parent.Id;
        var movie = new Movie { Code = "ABC-001", Title = "First", CreatedAt = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc) };
        var actor = new Actor { FirstName = "Mei", LastName = "Ito" };
        db.AddRange(movie, actor);
        await db.SaveChangesAsync();
        db.MovieTags.Add(new MovieTag { MovieId = movie.Id, TagId = child.Id });
        db.MovieActors.Add(new MovieActor { MovieId = movie.Id, ActorId = actor.Id });
        db.ActorAliases.Add(new ActorAlias { ActorId = actor.Id, Name = "Mei-chan" });
        db.CachedImages.Add(new CachedImage { Code = "ABC-001", Role = "poster", Variant = "thumb", StorageId = Guid.NewGuid() });
        db.Scenes.Add(new Scene { MovieId = movie.Id, Title = "Opening" });
        await db.SaveChangesAsync();
    }

    private static async Task AssertSeededAsync(AppDbContext db, int extraTags = 0)
    {
        var child = await db.Tags.Include(t => t.ParentTag).SingleAsync(t => t.Name == "Child");
        Assert.Equal("Parent", child.ParentTag?.Name);
        Assert.Equal(2 + extraTags, await db.Tags.CountAsync());
        var movie = await db.Movies.Include(m => m.MovieTags).Include(m => m.MovieActors).SingleAsync();
        Assert.Equal(("ABC-001", "First"), (movie.Code, movie.Title));
        Assert.Equal(new DateTime(2026, 1, 2, 3, 4, 5), DateTime.SpecifyKind(movie.CreatedAt, DateTimeKind.Unspecified));
        Assert.Equal(child.Id, Assert.Single(movie.MovieTags).TagId);
        Assert.Single(movie.MovieActors);
        Assert.Equal("Mei-chan", (await db.ActorAliases.SingleAsync()).Name);
        Assert.Equal("ABC-001", (await db.CachedImages.SingleAsync()).Code);
        Assert.Equal("Opening", (await db.Scenes.SingleAsync()).Title);
    }

    /// <summary>A SQLite database whatever provider the suite runs on, for the cross-provider tests.</summary>
    private static SqliteFileFactory SqliteFactory() => new();

    private static PostgresAppDbContext PostgresContext(string connectionString)
    {
        var options = new DbContextOptionsBuilder<PostgresAppDbContext>();
        JavbuddyDatabase.Configure(options, DatabaseProvider.Postgres, connectionString);
        return new PostgresAppDbContext(options.Options);
    }

    private sealed class SqliteFileFactory : IDbContextFactory<AppDbContext>, IDisposable
    {
        private readonly string path = Path.Combine(Path.GetTempPath(), $"javbuddy-copy-{Guid.NewGuid():N}.db");

        public SqliteFileFactory()
        {
            using var db = CreateDbContext();
            db.Database.Migrate();
        }

        public string ConnectionString => $"Data Source={path};Pooling=False";

        public AppDbContext CreateDbContext() => new(
            JavbuddyDatabase.Configure(new DbContextOptionsBuilder<AppDbContext>(), DatabaseProvider.Sqlite, ConnectionString).Options);

        public void Dispose() => File.Delete(path);
    }
}
