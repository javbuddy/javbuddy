using Javbuddy.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

namespace Javbuddy.Data;

/// <summary>
/// <see cref="AppDbContext"/> as configured for PostgreSQL, with its own migrations (<c>Migrations/Postgres</c>) and model
/// snapshot. It adds no data, only the Postgres store types: <c>citext</c> where SQLite uses NOCASE, unbounded
/// <c>text</c> for every other string, a stored <c>DateAdded</c> (Postgres can't index a virtual generated column) and UTC
/// timestamps.
/// </summary>
public class PostgresAppDbContext(DbContextOptions<PostgresAppDbContext> options) : AppDbContext(options)
{
    /// <summary>The oldest PostgreSQL major version Javbuddy supports.</summary>
    public const int MinimumServerVersion = 18;

    /// <summary>The case-insensitive text type (the citext extension) used where SQLite uses the NOCASE collation.</summary>
    public const string CaseInsensitiveTextType = "citext";

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasPostgresExtension(CaseInsensitiveTextType);
        base.OnModelCreating(modelBuilder);
        // Undated movies sort below every date, as on SQLite (see SqliteNullOrderingQuerySqlGeneratorFactory); Postgres can
        // only walk an index whose NULLS placement matches the sort's.
        modelBuilder.Entity<Movie>().HasIndex(m => new { m.MetaReleaseDate, m.Id })
            .HasNullSortOrder(NullSortOrder.NullsLast, NullSortOrder.NullsLast);
        UnboundedText(modelBuilder);
    }

    /// <summary>Stores every string as unbounded <c>text</c> rather than <c>character varying(n)</c>. SQLite never enforced
    /// a model's max lengths, so the app writes scraped and derived text (titles, cast lists, download links, error messages)
    /// with no limit; Postgres would refuse the whole save over one long value. A <c>[StringLength]</c> still validates a
    /// form; it just isn't a column limit on either database. <c>text</c> costs nothing over <c>varchar(n)</c> on Postgres.</summary>
    private static void UnboundedText(ModelBuilder modelBuilder)
    {
        foreach (var property in modelBuilder.Model.GetEntityTypes().SelectMany(e => e.GetProperties()))
        {
            if ((property.GetValueConverter()?.ProviderClrType ?? property.GetProviderClrType() ?? property.ClrType) == typeof(string))
            {
                property.SetMaxLength(null);
            }
        }
    }

    /// <summary>Every <see cref="DateTime"/> is a UTC instant (<c>timestamp with time zone</c>). Npgsql refuses to write one
    /// whose <see cref="DateTime.Kind"/> isn't UTC, while SQLite (and so a value read from a SQLite backup) has no kind at
    /// all, so a value without one is taken as the UTC it always was, and a local one is converted.</summary>
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
        base.ConfigureConventions(configurationBuilder);
    }

    protected override void CaseInsensitive(PropertyBuilder property) => property.HasColumnType(CaseInsensitiveTextType);

    /// <summary>Postgres timestamps keep microseconds, a tenth of a <see cref="DateTime"/> tick, so a file's timestamp would
    /// never again equal the file system's and every scan would see every file as changed. It's stored as exact UTC ticks.</summary>
    protected override void FileTimestamp(PropertyBuilder property) =>
        property.HasConversion(new UtcTicksConverter()).HasColumnType("bigint");

    protected override bool StoresDateAdded => true;

    protected override void RegisterDbFunctions(ModelBuilder modelBuilder) =>
        DbText.RegisterPostgres(modelBuilder, this.GetService<IRelationalTypeMappingSource>());

    private sealed class UtcDateTimeConverter() : ValueConverter<DateTime, DateTime>(
        value => value.Kind == DateTimeKind.Utc ? value
            : value.Kind == DateTimeKind.Local ? value.ToUniversalTime()
            : DateTime.SpecifyKind(value, DateTimeKind.Utc),
        value => DateTime.SpecifyKind(value, DateTimeKind.Utc));

    private sealed class UtcTicksConverter() : ValueConverter<DateTime, long>(
        value => (value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : value).Ticks,
        ticks => new DateTime(ticks, DateTimeKind.Utc));
}
