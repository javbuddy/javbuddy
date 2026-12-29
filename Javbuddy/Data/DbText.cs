using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;

namespace Javbuddy.Data;

/// <summary>
/// Case-insensitive text comparisons that mean the same on both providers, for use inside EF Core queries only.
/// SQLite: <see cref="NoCase"/> is <c>expr COLLATE NOCASE</c> and <see cref="Like"/> is SQLite's <c>LIKE</c>, which
/// ignores ASCII case on every column. Postgres: both cast to <c>citext</c>, whose equality and <c>LIKE</c> ignore case
/// (and, unlike an ICU case-insensitive collation, keep hiragana/katakana and half/full-width forms distinct, as SQLite
/// does). Use these rather than <c>EF.Functions.Like</c>/<c>EF.Functions.Collate</c>, whose meaning differs per provider.
/// </summary>
public static class DbText
{
    /// <summary>Compares <paramref name="value"/> case-insensitively: <c>DbText.NoCase(a.LastName + " " + a.FirstName) == name</c>.
    /// Columns already declared case-insensitive in the model don't need it.</summary>
    public static string NoCase(string? value) => throw Untranslated(nameof(NoCase));

    /// <summary>A case-insensitive <c>LIKE</c>; build the pattern with <c>SqlLike</c> and pass <c>SqlLike.EscapeChar</c>.</summary>
    public static bool Like(string? matchExpression, string pattern, string escapeCharacter) => throw Untranslated(nameof(Like));

    /// <summary><paramref name="value"/> without hyphens and spaces, for comparing codes however they are punctuated. On
    /// Postgres <c>Replace</c> on a citext column runs citext's own <c>replace</c>, a regular expression per row; this
    /// replaces in plain text.</summary>
    public static string WithoutSeparators(string value) => throw Untranslated(nameof(WithoutSeparators));

    private static InvalidOperationException Untranslated(string name) =>
        new($"{nameof(DbText)}.{name} only works inside an EF Core query.");

    internal static void RegisterSqlite(ModelBuilder modelBuilder, IRelationalTypeMappingSource typeMappings)
    {
        var boolMapping = typeMappings.FindMapping(typeof(bool))!;
        var text = typeMappings.FindMapping(typeof(string))!;
        modelBuilder.HasDbFunction(typeof(DbText).GetMethod(nameof(NoCase))!)
            .HasTranslation(args => new CollateExpression(args[0], "NOCASE"));
        modelBuilder.HasDbFunction(typeof(DbText).GetMethod(nameof(Like))!)
            .HasTranslation(args => new LikeExpression(args[0], args[1], args[2], boolMapping));
        modelBuilder.HasDbFunction(typeof(DbText).GetMethod(nameof(WithoutSeparators))!)
            .HasTranslation(args => RemoveSeparators(args[0], text));
    }

    internal static void RegisterPostgres(ModelBuilder modelBuilder, IRelationalTypeMappingSource typeMappings)
    {
        var citext = typeMappings.FindMapping(PostgresAppDbContext.CaseInsensitiveTextType)!;
        var boolMapping = typeMappings.FindMapping(typeof(bool))!;
        var text = typeMappings.FindMapping("text")!;
        SqlExpression Cast(SqlExpression value, RelationalTypeMapping to) => new SqlUnaryExpression(ExpressionType.Convert, value, typeof(string), to);
        // Postgres's replace() and the like return text even for a citext column, but EF takes the result for citext and
        // would leave the cast out as redundant. Going through text keeps it in.
        SqlExpression AsCitext(SqlExpression value) => Cast(value is SqlFunctionExpression ? Cast(value, text) : value, citext);

        modelBuilder.HasDbFunction(typeof(DbText).GetMethod(nameof(NoCase))!)
            .HasTranslation(args => AsCitext(args[0]));
        // citext's LIKE is ILIKE; the cast also makes a plain text column (titles) match case-insensitively, like SQLite.
        modelBuilder.HasDbFunction(typeof(DbText).GetMethod(nameof(Like))!)
            .HasTranslation(args => new LikeExpression(AsCitext(args[0]), args[1], args[2], boolMapping));
        modelBuilder.HasDbFunction(typeof(DbText).GetMethod(nameof(WithoutSeparators))!)
            .HasTranslation(args => RemoveSeparators(Cast(args[0], text), text));
    }

    private static SqlExpression RemoveSeparators(SqlExpression value, RelationalTypeMapping text)
    {
        SqlExpression Remove(SqlExpression from, string separator) => new SqlFunctionExpression(
            "replace",
            [from, new SqlConstantExpression(separator, text), new SqlConstantExpression("", text)],
            nullable: true,
            argumentsPropagateNullability: [true, false, false],
            typeof(string),
            text);
        return Remove(Remove(value, "-"), " ");
    }
}
