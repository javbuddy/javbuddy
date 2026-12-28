using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace Javbuddy.Data;

/// <summary>
/// What this build's model has that a database at an older migration doesn't yet: whole tables, and columns of tables it
/// does have. Read from the metadata of the database's own last applied migration (its target model), never from the
/// database, so it needs no SQL. A context built with <see cref="OpenSqlite"/> or <see cref="OpenPostgres"/> leaves those
/// tables and columns out of its model, so it can read such a database through EF Core (a query names only columns the
/// older schema has) and write the same rows into a newer one (<see cref="ForWritingInto"/> says what goes into the columns
/// the rows lack).
/// It backs the pre-upgrade backup on Postgres, which is read before the migrations run. A column or table the newer
/// build dropped or renamed isn't in this build's model at all, so it can't be read; a type this build reads differently
/// fails the read, loudly.
/// </summary>
public sealed class OlderSchema
{
    private readonly HashSet<Type> missingTables;
    private readonly HashSet<(Type Entity, string Property)> missingColumns;

    private OlderSchema(HashSet<Type> missingTables, HashSet<(Type, string)> missingColumns)
    {
        this.missingTables = missingTables;
        this.missingColumns = missingColumns;
        Key = string.Join(";", missingTables.Select(t => t.FullName).Concat(missingColumns.Select(c => $"{c.Item1.FullName}.{c.Item2}"))
            .Order(StringComparer.Ordinal));
    }

    /// <summary>The schema of a database with every migration applied: nothing missing.</summary>
    public static OlderSchema Current { get; } = new([], []);

    /// <summary>True when the database has every table and column of this build's model.</summary>
    public bool IsCurrent => missingTables.Count == 0 && missingColumns.Count == 0;

    /// <summary>The model's tables the older database doesn't have, by entity type.</summary>
    public IReadOnlyCollection<Type> MissingTables => missingTables;

    /// <summary>The model's columns (by entity type and property name) the older database doesn't have, in tables it has.</summary>
    public IReadOnlyCollection<(Type Entity, string Property)> MissingColumns => missingColumns;

    /// <summary>Identifies the trimmed model, so EF Core caches one per distinct schema.</summary>
    internal string Key { get; }

    /// <summary>The schema the database behind <paramref name="db"/> has: its last applied migration's target model,
    /// compared with this build's. <see cref="Current"/> when nothing is pending, nothing is applied, or the last applied
    /// migration isn't one this build knows (the startup check refuses such a database before this matters).</summary>
    public static async Task<OlderSchema> OfAsync(AppDbContext db, CancellationToken ct = default)
    {
        var lastApplied = (await db.Database.GetAppliedMigrationsAsync(ct)).LastOrDefault();
        var migrations = db.GetService<IMigrationsAssembly>();
        if (lastApplied is null || lastApplied == migrations.Migrations.Keys.LastOrDefault()
            || !migrations.Migrations.TryGetValue(lastApplied, out var migrationType))
        {
            return Current;
        }

        var migration = migrations.CreateMigration(migrationType, db.Database.ProviderName!);
        var targetModel = migration.TargetModel is IMutableModel mutable ? mutable.FinalizeModel() : migration.TargetModel;
        var older = db.GetService<IModelRuntimeInitializer>()
            .Initialize(targetModel!, designTime: true, validationLogger: null)
            .GetRelationalModel();

        var tables = new HashSet<Type>();
        var columns = new HashSet<(Type, string)>();
        foreach (var entityType in db.Model.GetEntityTypes())
        {
            var tableName = entityType.GetTableName();
            var table = tableName is null ? null : older.FindTable(tableName, entityType.GetSchema());
            if (table is null)
            {
                tables.Add(entityType.ClrType);
                continue;
            }
            var store = StoreObjectIdentifier.Table(tableName!, entityType.GetSchema());
            foreach (var property in entityType.GetProperties())
            {
                if (property.GetColumnName(store) is { } column && table.FindColumn(column) is null)
                {
                    columns.Add((entityType.ClrType, property.Name));
                }
            }
        }
        return new OlderSchema(tables, columns);
    }

    /// <summary>What a copy of rows at this schema writes into <paramref name="current"/>, a database with every migration
    /// applied: the schema to open it with (<see cref="OpenSqlite"/>), and the value of each column that has and this schema
    /// lacks: the default its migration gave the rows it found. Throws for a NOT NULL column without one. The column's
    /// default in the database can't be relied on: SQLite rebuilds a table from the model, which declares no defaults, so any
    /// later rebuild drops it and an insert that leaves the column out fails.</summary>
    public (OlderSchema Schema, IReadOnlyDictionary<(Type Entity, string Property), object> Values) ForWritingInto(AppDbContext current)
    {
        var values = new Dictionary<(Type, string), object>();
        if (missingColumns.Count == 0)
        {
            return (this, values);
        }

        var defaults = MigrationDefaults(current);
        foreach (var (entity, name) in missingColumns)
        {
            var entityType = current.Model.FindEntityType(entity)!;
            var property = entityType.FindProperty(name)!;
            var table = StoreObjectIdentifier.Table(entityType.GetTableName()!, entityType.GetSchema());
            if (property.GetBeforeSaveBehavior() == PropertySaveBehavior.Ignore)
            {
                // Computed by the database.
                continue;
            }
            var stored = defaults.GetValueOrDefault((table.Name, property.GetColumnName(table)!));
            var value = stored is not null && property.GetTypeMapping().Converter is { } converter ? converter.ConvertFromProvider(stored) : stored;
            if (value is not null)
            {
                values[(entity, name)] = value;
            }
            else if (!property.IsColumnNullable(table))
            {
                throw new NotSupportedException(
                    $"The migration that added the NOT NULL column {table.Name}.{property.GetColumnName(table)} gives it no defaultValue, so rows from before it can't be copied.");
            }
        }
        return (new OlderSchema(missingTables, [.. missingColumns.Where(column => !values.ContainsKey(column))]), values);
    }

    /// <summary>The default each column was added with, or if that had none, the one a later migration gave its
    /// NULLs when it made the column NOT NULL, by table and column name.</summary>
    private static Dictionary<(string Table, string Column), object?> MigrationDefaults(AppDbContext db)
    {
        var defaults = new Dictionary<(string, string), object?>();
        var migrations = db.GetService<IMigrationsAssembly>();
        foreach (var migrationType in migrations.Migrations.Values)
        {
            foreach (var operation in migrations.CreateMigration(migrationType, db.Database.ProviderName!).UpOperations)
            {
                if (operation is AddColumnOperation added)
                {
                    defaults[(added.Table, added.Name)] = added.DefaultValue;
                }
                else if (operation is AlterColumnOperation { DefaultValue: not null, IsNullable: false } altered && defaults.GetValueOrDefault((altered.Table, altered.Name)) is null)
                {
                    defaults[(altered.Table, altered.Name)] = altered.DefaultValue;
                }
            }
        }
        return defaults;
    }

    /// <summary>A SQLite context whose model has only what this schema has. Not for migrating: its model differs from the
    /// migrations' on purpose. It runs its commands on one reused command object (<see cref="ReusedCommandConnection"/>),
    /// which makes it a faster target for a copy.</summary>
    public AppDbContext OpenSqlite(string connectionString)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>();
        // The options JavbuddyDatabase.Configure sets, on this connection instead of a connection string.
        options.UseSqlite(new ReusedCommandConnection(connectionString), contextOwnsConnection: true, JavbuddyDatabase.ConfigureSqlite);
        return IsCurrent ? new AppDbContext(options.Options) : new TrimmedSqliteContext(Cached(options).Options, this);
    }

    /// <summary>A Postgres context (without the app's interceptors) whose model has only what this schema has. Not for
    /// migrating: its model differs from the migrations' on purpose.</summary>
    public PostgresAppDbContext OpenPostgres(string connectionString)
    {
        var options = new DbContextOptionsBuilder<PostgresAppDbContext>();
        JavbuddyDatabase.Configure(options, DatabaseProvider.Postgres, connectionString);
        return IsCurrent ? new PostgresAppDbContext(options.Options) : new TrimmedPostgresContext(Cached(options).Options, this);
    }

    private static TBuilder Cached<TBuilder>(TBuilder options) where TBuilder : DbContextOptionsBuilder
    {
        options.ReplaceService<IModelCacheKeyFactory, TrimmedModelCacheKeyFactory>();
        return options;
    }

    private void Trim(ModelBuilder modelBuilder)
    {
        // Columns first: a missing table's foreign key column on an existing table goes with the table's navigation.
        foreach (var (entity, property) in missingColumns)
        {
            modelBuilder.Entity(entity).Ignore(property);
        }
        foreach (var entity in missingTables)
        {
            modelBuilder.Ignore(entity);
        }
    }

    private interface ITrimmed
    {
        OlderSchema Schema { get; }
    }

    private sealed class TrimmedSqliteContext(DbContextOptions<AppDbContext> options, OlderSchema schema) : AppDbContext(options), ITrimmed
    {
        public OlderSchema Schema => schema;

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            schema.Trim(modelBuilder);
        }
    }

    private sealed class TrimmedPostgresContext(DbContextOptions<PostgresAppDbContext> options, OlderSchema schema)
        : PostgresAppDbContext(options), ITrimmed
    {
        public OlderSchema Schema => schema;

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            schema.Trim(modelBuilder);
        }
    }

    /// <summary>EF Core caches one model per context type by default; a trimmed one differs per schema.</summary>
    private sealed class TrimmedModelCacheKeyFactory : IModelCacheKeyFactory
    {
        public object Create(DbContext context, bool designTime) =>
            context is ITrimmed trimmed ? (context.GetType(), trimmed.Schema.Key, designTime) : (context.GetType(), designTime);
    }
}
