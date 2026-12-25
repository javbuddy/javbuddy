using Javbuddy.Data;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Tests.TestSupport;

/// <summary>
/// Saves a test's starting rows through a context of their own, so a test states what it stores rather than how.
/// The entities are detached once a method returns: read their ids and other values, but don't expect a later change to
/// them to be saved. A test that needs a tracked entity, or several saves in one context, opens a context itself.
/// </summary>
public static class DbSeedingExtensions
{
    /// <summary>Saves one entity, with whatever hangs off it, and returns it with its generated id.</summary>
    public static async Task<T> AddAsync<T>(this IDbContextFactory<AppDbContext> factory, T entity) where T : class
    {
        await factory.AddRangeAsync(entity);
        return entity;
    }

    /// <summary>Saves entities of any type together, in one save.</summary>
    public static Task AddRangeAsync(this IDbContextFactory<AppDbContext> factory, params object[] entities) =>
        factory.AddRangeAsync((IEnumerable<object>)entities);

    /// <inheritdoc cref="AddRangeAsync(IDbContextFactory{AppDbContext}, object[])"/>
    public static async Task AddRangeAsync(this IDbContextFactory<AppDbContext> factory, IEnumerable<object> entities)
    {
        await using var db = await factory.CreateDbContextAsync();
        db.AddRange(entities);
        await db.SaveChangesAsync();
    }

    /// <summary><see cref="AddAsync{T}"/> for a synchronous test, as many bUnit tests are.</summary>
    public static T Add<T>(this IDbContextFactory<AppDbContext> factory, T entity) where T : class
    {
        factory.AddRange(entity);
        return entity;
    }

    /// <summary><see cref="AddRangeAsync(IDbContextFactory{AppDbContext}, object[])"/> for a synchronous test.</summary>
    public static void AddRange(this IDbContextFactory<AppDbContext> factory, params object[] entities) =>
        factory.AddRange((IEnumerable<object>)entities);

    /// <inheritdoc cref="AddRange(IDbContextFactory{AppDbContext}, object[])"/>
    public static void AddRange(this IDbContextFactory<AppDbContext> factory, IEnumerable<object> entities)
    {
        using var db = factory.CreateDbContext();
        db.AddRange(entities);
        db.SaveChanges();
    }
}
