using System.Runtime.CompilerServices;
using Javbuddy.Data;
using Microsoft.AspNetCore.Components;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Javbuddy.Tests.Startup;

/// <summary>
/// CA1852 only sees types that aren't visible outside their assembly, and not the ones declared in a .razor file;
/// most of the app's classes are public. This covers the whole "seal what nothing derives from" rule in AGENTS.md.
/// </summary>
public class SealedTypesTests
{
    [Fact]
    public void AppClasses_AreSealed_UnlessSomethingDerivesFromThem()
    {
        var app = typeof(AppDbContext).Assembly;
        Type[] all = [.. app.GetTypes(), .. typeof(SealedTypesTests).Assembly.GetTypes()];
        var bases = all
            .Select(t => t.BaseType)
            .Where(b => b is not null)
            .Select(b => b!.IsGenericType ? b.GetGenericTypeDefinition() : b)
            .ToHashSet();

        var open = app.GetTypes()
            .Where(t => t.IsClass)
            // A static class is abstract and sealed, so "not sealed and not abstract" leaves it out as well.
            .Where(t => !t.IsSealed && !t.IsAbstract)
            // Closures, state machines and the like, which the compiler names with angle brackets.
            .Where(t => !t.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false) && !t.FullName!.Contains('<'))
            // Razor components are generated as open partial classes; migrations and model snapshots come from EF Core's scaffolder.
            .Where(t => !typeof(IComponent).IsAssignableFrom(t) && !typeof(Migration).IsAssignableFrom(t) && !typeof(ModelSnapshot).IsAssignableFrom(t))
            // The entry point's class, and the class Razor generates for an _Imports.razor file.
            .Where(t => t.Name is not ("Program" or "_Imports"))
            .Where(t => !bases.Contains(t))
            .Select(t => t.FullName)
            .Order()
            .ToList();

        Assert.True(open.Count == 0, "Seal these classes (nothing derives from them):\n" + string.Join("\n", open));
    }
}
