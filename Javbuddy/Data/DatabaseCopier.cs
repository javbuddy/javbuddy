using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Javbuddy.Data;

/// <summary>
/// Replaces every row of one Javbuddy database with the rows of another with the same schema, through EF Core on both
/// sides, so it works between any two providers. It backs the portable backups: a Postgres backup is its rows copied
/// into a SQLite file, and restoring a backup into Postgres copies them back. Tables are copied in foreign-key order
/// (principals first), each row with its original key, and nothing runs the app's interceptors, so the copy is exact.
/// The caller owns the transactions: one on the target makes the copy all-or-nothing, a snapshot one on the source
/// makes it consistent.
/// </summary>
public static class DatabaseCopier
{
    /// <summary>Rows per save. Postgres takes a save's rows in few round trips, so more is better there; SQLite runs in
    /// this process, where a small batch does the same work on memory that is still in the processor's cache.</summary>
    private const int PostgresBatchSize = 1000;
    private const int SqliteBatchSize = 50;

    private static readonly MethodInfo CopyTableMethod =
        typeof(DatabaseCopier).GetMethod(nameof(CopyTableAsync), BindingFlags.NonPublic | BindingFlags.Static)!;

    /// <summary>Empties <paramref name="target"/>, copies all rows from <paramref name="source"/> into it and returns how many.
    /// It doesn't look for rows a Postgres target would refuse: call <see cref="ThrowIfIncompatibleAsync"/> first, which
    /// reads the whole source and names every problem. Without it the copy fails at the first one.
    /// Emptying deletes table by table, so the target must hold no rows that reference rows of their own table (a SQLite
    /// target, where a subtag would block deleting its parent tag): callers pass a fresh file or a truncated database.
    /// <paramref name="missingValues"/> holds what every row gets in the columns the source doesn't have, by entity type and
    /// property name (see <see cref="OlderSchema.ForWritingInto"/>).</summary>
    public static async Task<int> CopyAllAsync(AppDbContext source, AppDbContext target, CancellationToken ct = default,
        IReadOnlyDictionary<(Type Entity, string Property), object>? missingValues = null)
    {
        var tables = TablesInInsertOrder(target.Model);
        // A freshly migrated database isn't empty: migrations seed some rows (the default DeoVR groups).
        foreach (var entityType in tables.Reverse())
        {
            await ((Task<int>)ClearTableMethod.MakeGenericMethod(entityType.ClrType).Invoke(null, [target, ct])!);
        }

        target.ChangeTracker.AutoDetectChangesEnabled = false;
        var batchSize = PostgresBatchSize;
        if (target.Database.IsSqlite())
        {
            batchSize = SqliteBatchSize;
            // A savepoint per save only helps a caller that goes on after a failed one; a failed copy is rolled back whole.
            target.Database.AutoSavepointsEnabled = false;
        }
        var total = 0;
        foreach (var entityType in tables)
        {
            // A table that references itself goes in one save, which EF orders so every parent row precedes its children.
            var values = missingValues?.Where(v => v.Key.Entity == entityType.ClrType).Select(v => (v.Key.Property, v.Value)).ToArray() ?? [];
            var task = (Task<int>)CopyTableMethod.MakeGenericMethod(entityType.ClrType)
                .Invoke(null, [source, target, HasSelfReference(entityType) ? int.MaxValue : batchSize, values, ct])!;
            total += await task;
        }
        return total;
    }

    /// <summary>The model's tables, each after every table it references. Throws for a model feature the copy can't
    /// carry over faithfully (inheritance, owned, shared-type or keyless entities), so adding one fails loudly here.</summary>
    public static IReadOnlyList<IEntityType> TablesInInsertOrder(IModel model)
    {
        var entityTypes = model.GetEntityTypes().ToList();
        foreach (var entityType in entityTypes)
        {
            if (entityType.BaseType is not null || entityType.GetDerivedTypes().Any() || entityType.IsOwned()
                || entityType.HasSharedClrType || entityType.FindPrimaryKey() is null || entityType.GetComplexProperties().Any())
            {
                throw new NotSupportedException(
                    $"{entityType.DisplayName()} uses a model feature {nameof(DatabaseCopier)} doesn't copy; extend it first.");
            }
        }

        var ordered = new List<IEntityType>();
        var visited = new HashSet<IEntityType>();
        var visiting = new HashSet<IEntityType>();
        void Visit(IEntityType entityType)
        {
            if (visited.Contains(entityType))
            {
                return;
            }
            if (!visiting.Add(entityType))
            {
                throw new NotSupportedException($"Foreign keys form a cycle through {entityType.DisplayName()}.");
            }
            foreach (var principal in entityType.GetForeignKeys().Select(fk => fk.PrincipalEntityType).Where(p => p != entityType))
            {
                Visit(principal);
            }
            visiting.Remove(entityType);
            visited.Add(entityType);
            ordered.Add(entityType);
        }
        foreach (var entityType in entityTypes.OrderBy(e => e.GetTableName(), StringComparer.Ordinal))
        {
            Visit(entityType);
        }
        return ordered;
    }

    private static readonly MethodInfo ClearTableMethod =
        typeof(DatabaseCopier).GetMethod(nameof(ClearTableAsync), BindingFlags.NonPublic | BindingFlags.Static)!;

    private static Task<int> ClearTableAsync<TEntity>(AppDbContext target, CancellationToken ct) where TEntity : class =>
        target.Set<TEntity>().ExecuteDeleteAsync(ct);

    private static bool HasSelfReference(IEntityType entityType) =>
        entityType.GetForeignKeys().Any(fk => fk.PrincipalEntityType == entityType);

    private static async Task<int> CopyTableAsync<TEntity>(AppDbContext source, AppDbContext target, int batchSize,
        (string Property, object Value)[] missingValues, CancellationToken ct)
        where TEntity : class
    {
        var count = 0;
        var pending = 0;
        await foreach (var row in source.Set<TEntity>().AsNoTracking().AsAsyncEnumerable().WithCancellation(ct))
        {
            var entry = target.Entry(row);
            foreach (var (property, value) in missingValues)
            {
                // Else the row would keep the property's initial value, which can differ from what the migration gave it.
                entry.Property(property).CurrentValue = value;
            }
            entry.State = EntityState.Added;
            count++;
            if (++pending >= batchSize)
            {
                await target.SaveChangesAsync(ct);
                target.ChangeTracker.Clear();
                pending = 0;
            }
        }
        if (pending > 0)
        {
            await target.SaveChangesAsync(ct);
            target.ChangeTracker.Clear();
        }
        // EF Core doesn't check that an insert added its row, and a copy that lacks one must not pass for a backup.
        var stored = await target.Set<TEntity>().CountAsync(ct);
        if (stored != count)
        {
            throw new InvalidOperationException($"Copied {count} rows of {typeof(TEntity).Name}, but the target holds {stored}.");
        }
        return count;
    }

    /// <summary>Throws, naming every problem <see cref="FindIncompatibleValuesAsync"/> finds, if there is any.</summary>
    public static async Task ThrowIfIncompatibleAsync(AppDbContext source, IModel targetModel, CancellationToken ct = default)
    {
        if (await FindIncompatibleValuesAsync(source, targetModel, ct) is { Count: > 0 } problems)
        {
            throw new InvalidOperationException(
                "Some rows can't be stored in this database, so nothing was copied: " + string.Join("; ", problems) + ".");
        }
    }

    /// <summary>What in <paramref name="source"/> (SQLite, which enforces none of it) a Postgres database with
    /// <paramref name="targetModel"/> would refuse: a NUL character in text, rows a
    /// unique index tells apart on SQLite but not on Postgres, where its case-insensitive (citext) columns ignore the case
    /// of every letter rather than only A to Z, and references to a row that doesn't exist (SQLite doesn't check them while
    /// EF Core rebuilds a table, for one). Each problem is described for the log, with examples.</summary>
    public static async Task<IReadOnlyList<string>> FindIncompatibleValuesAsync(AppDbContext source, IModel targetModel, CancellationToken ct = default)
    {
        var problems = new List<string>();
        var references = new ReferenceCheck(targetModel);
        var scans = new List<TableScan>();
        // Insert order, so the keys a table refers to are known when it is scanned.
        foreach (var entityType in TablesInInsertOrder(targetModel))
        {
            var scan = new TableScan(entityType, references);
            if (scan.IsEmpty)
            {
                continue;
            }
            var task = (Task)ScanTableMethod.MakeGenericMethod(entityType.ClrType).Invoke(null, [source, scan, ct])!;
            await task;
            references.CompleteTable(entityType);
            scan.ReleaseKeys();
            scans.Add(scan);
        }
        problems.AddRange(scans.OrderBy(scan => scan.Table, StringComparer.Ordinal).SelectMany(scan => scan.Problems()));
        problems.AddRange(references.Problems());
        return problems;
    }

    private static readonly MethodInfo ScanTableMethod =
        typeof(DatabaseCopier).GetMethod(nameof(ScanTableAsync), BindingFlags.NonPublic | BindingFlags.Static)!;

    private static async Task ScanTableAsync<TEntity>(AppDbContext source, TableScan scan, CancellationToken ct)
        where TEntity : class
    {
        await foreach (var row in source.Set<TEntity>().AsNoTracking().AsAsyncEnumerable().WithCancellation(ct))
        {
            scan.Add(row);
        }
    }

    private static bool IsCaseInsensitive(IProperty property) =>
        string.Equals(property.GetColumnType(), PostgresAppDbContext.CaseInsensitiveTextType, StringComparison.OrdinalIgnoreCase);

    private static object? StoredValue(IProperty property, object row)
    {
        var value = property.GetGetter().GetClrValueUsingContainingEntity(row);
        return property.GetTypeMapping().Converter is { } converter && value is not null ? converter.ConvertToProvider(value) : value;
    }

    /// <summary>One table's checks, fed one row at a time.</summary>
    private sealed class TableScan
    {
        private const int MaxExamples = 3;

        private readonly string _table;
        private readonly List<IProperty> _text;
        private readonly int[] _nul;
        private readonly List<UniqueCheck> _unique;
        private readonly ReferenceCheck _references;
        private readonly List<IKey> _referencedKeys;
        private readonly List<IForeignKey> _foreignKeys;

        public TableScan(IEntityType entityType, ReferenceCheck references)
        {
            _references = references;
            _referencedKeys = references.ReferencedKeysOf(entityType);
            _foreignKeys = [.. entityType.GetForeignKeys()];
            _table = entityType.GetTableName() ?? entityType.DisplayName();
            _text = entityType.GetProperties()
                .Where(p => (p.GetValueConverter()?.ProviderClrType ?? p.GetProviderClrType() ?? p.ClrType) == typeof(string))
                .Where(p => p.GetBeforeSaveBehavior() == PropertySaveBehavior.Save)
                .ToList();
            _nul = new int[_text.Count];
            _unique = entityType.GetIndexes()
                .Where(index => index.IsUnique && index.Properties.OfType<IProperty>().Any(IsCaseInsensitive))
                .Select(index => UniqueCheck.TryCreate(index))
                .OfType<UniqueCheck>()
                .ToList();
        }

        public string Table => _table;

        /// <summary>Drops the values seen, once the table is scanned; the clashes found stay.</summary>
        public void ReleaseKeys() => _unique.ForEach(check => check.ReleaseKeys());

        public bool IsEmpty => _text.Count == 0 && _unique.Count == 0 && _referencedKeys.Count == 0 && _foreignKeys.Count == 0;

        public void Add(object row)
        {
            for (var i = 0; i < _text.Count; i++)
            {
                if (StoredValue(_text[i], row) is not string text)
                {
                    continue;
                }
                if (text.Contains('\0', StringComparison.Ordinal))
                {
                    _nul[i]++;
                }
            }
            foreach (var check in _unique)
            {
                check.Add(row);
            }
            foreach (var key in _referencedKeys)
            {
                _references.AddKey(key, row);
            }
            foreach (var foreignKey in _foreignKeys)
            {
                _references.AddReference(foreignKey, row);
            }
        }

        public IEnumerable<string> Problems()
        {
            for (var i = 0; i < _text.Count; i++)
            {
                var column = $"{_table}.{_text[i].GetColumnName()}";
                if (_nul[i] > 0)
                {
                    yield return $"{column} ({_nul[i]} row(s) containing a NUL character)";
                }
            }
            foreach (var check in _unique)
            {
                if (check.Clashes.Count > 0)
                {
                    var examples = string.Join(", ", check.Clashes.Take(MaxExamples).Select(c => $"{c.First} / {c.Second}"));
                    yield return $"{_table} ({string.Join(", ", check.Properties.Select(p => p.GetColumnName()))}): "
                        + $"{check.Clashes.Count} row(s) differ from another only in letter case, which this database ignores ({examples})";
                }
            }
        }
    }

    /// <summary>Every foreign key's values checked against the keys they reference, while the tables are scanned in insert
    /// order: a table's referenced keys are all known before any other table refers to them, so a reference is looked up as
    /// its row is read and only the ones without a row are kept, and a table's keys are dropped once the last table
    /// referring to them is done. Values are compared as stored, with case-insensitive (citext) columns lower-cased as
    /// Postgres compares them.</summary>
    private sealed class ReferenceCheck
    {
        private const int MaxExamples = 3;

        private readonly Dictionary<IKey, HashSet<RowKey>> _keys = [];
        private readonly Dictionary<IKey, int> _uncheckedForeignKeys = [];
        private readonly Dictionary<IForeignKey, Dictionary<RowKey, int>> _missing = [];

        public ReferenceCheck(IModel model)
        {
            foreach (var foreignKey in model.GetEntityTypes().SelectMany(e => e.GetForeignKeys()))
            {
                _keys.TryAdd(foreignKey.PrincipalKey, []);
                _uncheckedForeignKeys[foreignKey.PrincipalKey] = _uncheckedForeignKeys.GetValueOrDefault(foreignKey.PrincipalKey) + 1;
                _missing[foreignKey] = [];
            }
        }

        public List<IKey> ReferencedKeysOf(IEntityType entityType) =>
            [.. _keys.Keys.Where(key => key.DeclaringEntityType == entityType)];

        public void AddKey(IKey key, object row)
        {
            if (KeyOf(key.Properties, row) is { } value)
            {
                _keys[key].Add(value);
            }
        }

        public void AddReference(IForeignKey foreignKey, object row)
        {
            // A row with any NULL in the foreign key references nothing.
            if (KeyOf(foreignKey.Properties, row) is { } value && !_keys[foreignKey.PrincipalKey].Contains(value))
            {
                var counts = _missing[foreignKey];
                counts[value] = counts.GetValueOrDefault(value) + 1;
            }
        }

        /// <summary>Call after a table's last row.</summary>
        public void CompleteTable(IEntityType entityType)
        {
            foreach (var foreignKey in entityType.GetForeignKeys())
            {
                var keys = _keys[foreignKey.PrincipalKey];
                if (foreignKey.PrincipalEntityType == entityType)
                {
                    // A row can refer to a later one of its own table (a subtag to its parent), read only after it.
                    foreach (var found in _missing[foreignKey].Keys.Where(keys.Contains).ToList())
                    {
                        _missing[foreignKey].Remove(found);
                    }
                }
                if (--_uncheckedForeignKeys[foreignKey.PrincipalKey] == 0)
                {
                    _keys[foreignKey.PrincipalKey] = [];
                }
            }
        }

        public IEnumerable<string> Problems()
        {
            foreach (var (foreignKey, missing) in _missing.OrderBy(r => r.Key.DeclaringEntityType.GetTableName(), StringComparer.Ordinal))
            {
                if (missing.Count == 0)
                {
                    continue;
                }
                var examples = string.Join(", ", missing.Keys.Take(MaxExamples).Select(key => key.Describe(foreignKey.Properties.Count)));
                yield return $"{foreignKey.DeclaringEntityType.GetTableName()} ({string.Join(", ", foreignKey.Properties.Select(p => p.GetColumnName()))}): "
                    + $"{missing.Values.Sum()} row(s) refer to a {foreignKey.PrincipalEntityType.GetTableName()} row that doesn't exist ({examples})";
            }
        }

        private static RowKey? KeyOf(IReadOnlyList<IProperty> properties, object row)
        {
            // Every key today is one or two integers, held without allocating; anything else is compared as text.
            if (properties.Count <= 2)
            {
                var first = StoredValue(properties[0], row);
                var second = properties.Count == 2 ? StoredValue(properties[1], row) : 0;
                if (first is null || second is null)
                {
                    return null;
                }
                if (first is int or long && second is int or long)
                {
                    return new RowKey(Convert.ToInt64(first), Convert.ToInt64(second), null);
                }
            }

            var parts = new string[properties.Count];
            for (var i = 0; i < properties.Count; i++)
            {
                if (StoredValue(properties[i], row) is not { } value)
                {
                    return null;
                }
                var text = Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
                parts[i] = IsCaseInsensitive(properties[i]) ? text.ToLowerInvariant() : text;
            }
            return new RowKey(0, 0, string.Join("\u001f", parts));
        }

        /// <summary>A key's values: one or two integers, or the text of any other kind of key.</summary>
        private readonly record struct RowKey(long First, long Second, string? Text)
        {
            public string Describe(int columns) =>
                Text?.Replace('\u001f', '/')
                ?? (columns == 1 ? FormattableString.Invariant($"{First}") : FormattableString.Invariant($"{First}/{Second}"));
        }
    }

    /// <summary>One unique index's keys as Postgres compares them: citext columns lower-cased (as citext does), rows with
    /// a NULL in the key never clashing (as in any unique index), and only the rows its filter covers. A filter this
    /// can't read skips the index; the restore's own transaction still refuses a clash then, it just isn't named here.</summary>
    private sealed class UniqueCheck
    {
        private readonly IProperty? _filterColumn;
        private readonly bool _filterIsNull;
        private readonly Dictionary<string, string> _seen = new(StringComparer.Ordinal);

        private UniqueCheck(IReadOnlyList<IProperty> properties, IProperty? filterColumn, bool filterIsNull)
        {
            Properties = properties;
            _filterColumn = filterColumn;
            _filterIsNull = filterIsNull;
        }

        public IReadOnlyList<IProperty> Properties { get; }

        public List<(string First, string Second)> Clashes { get; } = [];

        public void ReleaseKeys() => _seen.Clear();

        public static UniqueCheck? TryCreate(IIndex index)
        {
            var properties = index.Properties.OfType<IProperty>().ToList();
            if (properties.Count != index.Properties.Count)
            {
                return null;
            }
            if (index.GetFilter() is not { } filter)
            {
                return new UniqueCheck(properties, null, false);
            }
            var match = System.Text.RegularExpressions.Regex.Match(filter, "^\\s*\"(\\w+)\"\\s+IS\\s+(NOT\\s+)?NULL\\s*$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            var column = match.Success
                ? index.DeclaringEntityType.GetProperties().FirstOrDefault(p => p.GetColumnName() == match.Groups[1].Value)
                : null;
            return column is null ? null : new UniqueCheck(properties, column, !match.Groups[2].Success);
        }

        public void Add(object row)
        {
            if (_filterColumn is not null && (StoredValue(_filterColumn, row) is null) != _filterIsNull)
            {
                return;
            }
            var parts = new List<string>(Properties.Count);
            var display = new List<string>(Properties.Count);
            foreach (var property in Properties)
            {
                var value = StoredValue(property, row);
                if (value is null)
                {
                    return;
                }
                var text = Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
                display.Add(text);
                parts.Add(IsCaseInsensitive(property) ? text.ToLowerInvariant() : text);
            }
            var key = string.Join("\u001f", parts);
            var shown = string.Join(" ", display);
            if (!_seen.TryAdd(key, shown))
            {
                Clashes.Add((_seen[key], shown));
            }
        }
    }
}
