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
    private const int BatchSize = 1000;

    private static readonly MethodInfo CopyTableMethod =
        typeof(DatabaseCopier).GetMethod(nameof(CopyTableAsync), BindingFlags.NonPublic | BindingFlags.Static)!;

    /// <summary>Empties <paramref name="target"/>, copies all rows from <paramref name="source"/> into it and returns how many.
    /// When the target is Postgres and some rows can't go into it (see <see cref="FindIncompatibleValuesAsync"/>), nothing
    /// is written and it throws, naming every problem, so a restore can be fixed at the source rather than half-applied.
    /// Emptying deletes table by table, so the target must hold no rows that reference rows of their own table (a SQLite
    /// target, where a subtag would block deleting its parent tag): callers pass a fresh file or a truncated database.</summary>
    public static async Task<int> CopyAllAsync(AppDbContext source, AppDbContext target, CancellationToken ct = default)
    {
        if (target.Database.ProviderName != source.Database.ProviderName && !target.Database.IsSqlite())
        {
            await ThrowIfIncompatibleAsync(source, target.Model, ct);
        }

        var tables = TablesInInsertOrder(target.Model);
        // A freshly migrated database isn't empty: migrations seed some rows (the default DeoVR groups).
        foreach (var entityType in tables.Reverse())
        {
            await ((Task<int>)ClearTableMethod.MakeGenericMethod(entityType.ClrType).Invoke(null, [target, ct])!);
        }

        target.ChangeTracker.AutoDetectChangesEnabled = false;
        var total = 0;
        foreach (var entityType in tables)
        {
            var task = (Task<int>)CopyTableMethod.MakeGenericMethod(entityType.ClrType)
                .Invoke(null, [source, target, HasSelfReference(entityType), ct])!;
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

    private static async Task<int> CopyTableAsync<TEntity>(AppDbContext source, AppDbContext target, bool selfReferencing, CancellationToken ct)
        where TEntity : class
    {
        var count = 0;
        var pending = 0;
        await foreach (var row in source.Set<TEntity>().AsNoTracking().AsAsyncEnumerable().WithCancellation(ct))
        {
            target.Entry(row).State = EntityState.Added;
            count++;
            // A table that references itself goes in one save, which EF orders so every parent row precedes its children.
            if (++pending >= BatchSize && !selfReferencing)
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
    /// <paramref name="targetModel"/> would refuse: a value longer than its column allows, a NUL character in text, rows a
    /// unique index tells apart on SQLite but not on Postgres, where its case-insensitive (citext) columns ignore the case
    /// of every letter rather than only A to Z, and references to a row that doesn't exist (SQLite doesn't check them while
    /// EF Core rebuilds a table, for one). Each problem is described for the log, with examples.</summary>
    public static async Task<IReadOnlyList<string>> FindIncompatibleValuesAsync(AppDbContext source, IModel targetModel, CancellationToken ct = default)
    {
        var problems = new List<string>();
        var references = new ReferenceCheck(targetModel);
        foreach (var entityType in targetModel.GetEntityTypes().OrderBy(e => e.GetTableName(), StringComparer.Ordinal))
        {
            var scan = new TableScan(entityType, references);
            if (scan.IsEmpty)
            {
                continue;
            }
            var task = (Task)ScanTableMethod.MakeGenericMethod(entityType.ClrType).Invoke(null, [source, scan, ct])!;
            await task;
            problems.AddRange(scan.Problems());
        }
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
        private readonly int[] _overlong;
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
                .Where(p => (p.GetProviderClrType() ?? p.ClrType) == typeof(string))
                .Where(p => p.GetBeforeSaveBehavior() == PropertySaveBehavior.Save)
                .ToList();
            _overlong = new int[_text.Count];
            _nul = new int[_text.Count];
            _unique = entityType.GetIndexes()
                .Where(index => index.IsUnique && index.Properties.OfType<IProperty>().Any(IsCaseInsensitive))
                .Select(index => UniqueCheck.TryCreate(index))
                .OfType<UniqueCheck>()
                .ToList();
        }

        public bool IsEmpty => _text.Count == 0 && _unique.Count == 0 && _referencedKeys.Count == 0 && _foreignKeys.Count == 0;

        public void Add(object row)
        {
            for (var i = 0; i < _text.Count; i++)
            {
                if (StoredValue(_text[i], row) is not string text)
                {
                    continue;
                }
                // citext has no length limit on Postgres, whatever the model's max length says. varchar(n) counts characters,
                // where Length counts UTF-16 units (two for an emoji).
                if (!IsCaseInsensitive(_text[i]) && _text[i].GetMaxLength() is { } max && text.Length > max
                    && text.EnumerateRunes().Count() > max)
                {
                    _overlong[i]++;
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
                if (_overlong[i] > 0)
                {
                    yield return $"{column} ({_overlong[i]} row(s) over {_text[i].GetMaxLength()} characters)";
                }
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

    /// <summary>Every foreign key's values checked against the keys they reference, once every table has been scanned.
    /// Values are compared as stored, with case-insensitive (citext) columns lower-cased as Postgres compares them.</summary>
    private sealed class ReferenceCheck
    {
        private const int MaxExamples = 3;

        private readonly Dictionary<IKey, HashSet<string>> _keys = [];
        private readonly Dictionary<IForeignKey, Dictionary<string, int>> _references = [];

        public ReferenceCheck(IModel model)
        {
            foreach (var foreignKey in model.GetEntityTypes().SelectMany(e => e.GetForeignKeys()))
            {
                _keys.TryAdd(foreignKey.PrincipalKey, new HashSet<string>(StringComparer.Ordinal));
                _references[foreignKey] = new Dictionary<string, int>(StringComparer.Ordinal);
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
            if (KeyOf(foreignKey.Properties, row) is { } value)
            {
                var counts = _references[foreignKey];
                counts[value] = counts.GetValueOrDefault(value) + 1;
            }
        }

        public IEnumerable<string> Problems()
        {
            foreach (var (foreignKey, counts) in _references.OrderBy(r => r.Key.DeclaringEntityType.GetTableName(), StringComparer.Ordinal))
            {
                var keys = _keys[foreignKey.PrincipalKey];
                var missing = counts.Where(reference => !keys.Contains(reference.Key)).ToList();
                if (missing.Count == 0)
                {
                    continue;
                }
                var examples = string.Join(", ", missing.Take(MaxExamples).Select(reference => reference.Key.Replace('\u001f', '/')));
                yield return $"{foreignKey.DeclaringEntityType.GetTableName()} ({string.Join(", ", foreignKey.Properties.Select(p => p.GetColumnName()))}): "
                    + $"{missing.Sum(reference => reference.Value)} row(s) refer to a {foreignKey.PrincipalEntityType.GetTableName()} row that doesn't exist ({examples})";
            }
        }

        private static string? KeyOf(IReadOnlyList<IProperty> properties, object row)
        {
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
            return string.Join("\u001f", parts);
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
