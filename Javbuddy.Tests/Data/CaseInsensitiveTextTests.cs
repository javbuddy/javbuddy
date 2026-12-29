using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Tests.Data;

/// <summary>Case-insensitive matching must mean the same on SQLite (NOCASE, LIKE) and Postgres (citext): case is
/// ignored, but kana and character width are not. These run on whichever provider the suite runs on.</summary>
public class CaseInsensitiveTextTests
{
    [Fact]
    public async Task CaseInsensitiveColumn_EqualityIgnoresCase()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new Movie { Code = "ABC-123" });

        await using var read = factory.CreateDbContext();
        var code = "abc-123";
        Assert.True(await read.Movies.AnyAsync(m => m.Code == code));
    }

    [Fact]
    public async Task CaseInsensitiveColumn_UniqueIndexRejectsACaseOnlyDuplicate()
    {
        using var factory = new TestDbContextFactory();
        await using var db = factory.CreateDbContext();
        db.Tags.Add(new Tag { Name = "Drama" });
        await db.SaveChangesAsync();

        await using var other = factory.CreateDbContext();
        other.Tags.Add(new Tag { Name = "DRAMA" });
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => other.SaveChangesAsync());
        Assert.True(DbConstraintErrors.IsDuplicateKey(ex));
    }

    [Fact]
    public async Task CaseInsensitiveColumn_KeepsHiraganaKatakanaAndWidthApart()
    {
        using var factory = new TestDbContextFactory();
        await using var db = factory.CreateDbContext();
        // Hiragana, katakana and half-width katakana spellings of the same sound are different names.
        db.Tags.AddRange(new Tag { Name = "ひかり" }, new Tag { Name = "ヒカリ" }, new Tag { Name = "ﾋｶﾘ" });
        await db.SaveChangesAsync();

        Assert.Equal(1, await db.Tags.CountAsync(t => t.Name == "ヒカリ"));
    }

    [Fact]
    public async Task NoCase_MatchesAConcatenationRegardlessOfCase()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new Actor { FirstName = "Mei", LastName = "Ito" });

        await using var read = factory.CreateDbContext();
        var name = "ito mei";
        Assert.True(await read.Actors.AnyAsync(a => a.LastName != null && DbText.NoCase(a.LastName + " " + a.FirstName) == name));
        Assert.False(await read.Actors.AnyAsync(a => a.LastName != null && DbText.NoCase(a.LastName + " " + a.FirstName) == "ito mai"));
    }

    [Fact]
    public async Task NoCase_MatchesAFunctionOverACaseInsensitiveColumn_RegardlessOfCase()
    {
        using var factory = new TestDbContextFactory();
        await using var db = factory.CreateDbContext();
        db.Actors.Add(new Actor { FirstName = "Mei Ito" });
        await db.SaveChangesAsync();

        // Postgres's replace() turns a citext column into case-sensitive text.
        string[] names = ["meiito"];
        Assert.True(await db.Actors.AnyAsync(a => names.Contains(DbText.NoCase(a.FirstName.Replace(" ", "")))));
    }

    [Fact]
    public async Task WithoutSeparators_IgnoresHyphensAndSpaces_AndLikeStillIgnoresCase()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new Movie { Code = "Abc-12 3" });

        await using var read = factory.CreateDbContext();
        var query = read.Movies.Where(m => DbText.Like(DbText.WithoutSeparators(m.Code), "aBC123", SqlLike.EscapeChar));
        Assert.Equal(1, await query.CountAsync());
        // In plain text on Postgres: citext's own replace is a regular expression per row.
        if (read.Database.IsNpgsql()) Assert.Contains("\"Code\"::text", query.ToQueryString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task NoCase_WorksWithAListOfValues()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new IgnoredTag { Value = "Sample Video" });

        await using var read = factory.CreateDbContext();
        var values = new List<string> { "sample video", "other" };
        Assert.Equal(1, await read.IgnoredTags.CountAsync(i => values.Contains(DbText.NoCase(i.Value))));
    }

    [Fact]
    public async Task Like_IgnoresCaseOnAPlainColumn_AndTakesTheEscapedWildcardsLiterally()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddRangeAsync(
            new Movie { Code = "AAA-001", Title = "Summer Story" },
            new Movie { Code = "AAA-002", Title = "100% Summer_Fun" },
            new Movie { Code = "AAA-003", Title = "Winter" });

        await using var read = factory.CreateDbContext();
        Assert.Equal(["AAA-001", "AAA-002"], await Codes(read, SqlLike.Contains("SUMMER")));
        Assert.Equal(["AAA-002"], await Codes(read, SqlLike.Contains("100%")));
        Assert.Equal(["AAA-002"], await Codes(read, SqlLike.Contains("r_f")));
        Assert.Empty(await Codes(read, SqlLike.Contains("ummer_S")));

        static Task<List<string>> Codes(AppDbContext db, string pattern) => db.Movies
            .Where(m => m.Title != null && DbText.Like(m.Title, pattern, SqlLike.EscapeChar))
            .OrderBy(m => m.Code)
            .Select(m => m.Code)
            .ToListAsync();
    }

    [Fact]
    public async Task Like_PrefixOnACaseInsensitiveColumn()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddRangeAsync(new Movie { Code = "SSIS-001" }, new Movie { Code = "SSNI-001" });

        await using var read = factory.CreateDbContext();
        var pattern = SqlLike.StartsWith("ssis");
        Assert.Equal(["SSIS-001"], await read.Movies.Where(m => DbText.Like(m.Code, pattern, SqlLike.EscapeChar)).Select(m => m.Code).ToListAsync());
    }
}
