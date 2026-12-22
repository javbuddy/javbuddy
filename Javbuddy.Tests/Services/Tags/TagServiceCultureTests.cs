using System.Globalization;
using Javbuddy.Models;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.Tags;
using Javbuddy.Tests.TestSupport;
using NSubstitute;

namespace Javbuddy.Tests.Services.Tags;

/// <summary>In a Turkish locale "i" upper-cases to "İ", so comparing upper-cased text there misses "I".</summary>
public sealed class TagServiceCultureTests : IDisposable
{
    private readonly CultureInfo previous = CultureInfo.CurrentCulture;

    public TagServiceCultureTests() => CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");

    public void Dispose() => CultureInfo.CurrentCulture = previous;

    [Fact]
    public async Task GetTagTree_SearchIgnoresCase_WhateverTheServersLanguage()
    {
        using var factory = new TestDbContextFactory();
        await using (var db = factory.CreateDbContext())
        {
            db.Tags.Add(new Tag { Name = "bikini" });
            await db.SaveChangesAsync();
        }

        var tree = await new TagService(factory, Substitute.For<INfoSyncService>()).GetTagTreeAsync("BIKINI");

        Assert.Equal("bikini", Assert.Single(tree).Name);
    }

    [Fact]
    public async Task GetMergeCandidates_SortByNameLikeTheTagList_WhateverTheServersLanguage()
    {
        using var factory = new TestDbContextFactory();
        var source = new Tag { Name = "bikini" };
        await using (var db = factory.CreateDbContext())
        {
            db.Tags.AddRange(source, new Tag { Name = "Ägypten" }, new Tag { Name = "Zoom" });
            await db.SaveChangesAsync();
        }

        var candidates = await new TagService(factory, Substitute.For<INfoSyncService>()).GetMergeCandidatesAsync(source.Id);

        Assert.Equal(["Zoom", "Ägypten"], candidates.Select(c => c.Name));
    }
}
