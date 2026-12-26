using System.Runtime.CompilerServices;
using Javbuddy.Data;
using Microsoft.AspNetCore.Components;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Javbuddy.Tests.Startup;

/// <summary>
/// CA1852 only sees types that aren't visible outside their assembly, and most of the app's classes are public.
/// This covers the rest of the "seal what nothing derives from" rule in AGENTS.md.
/// </summary>
public class SealedTypesTests
{
    [Fact]
    public void PublicAppClasses_AreSealed_UnlessSomethingDerivesFromThem()
    {
        var app = typeof(AppDbContext).Assembly;
        Type[] all = [.. app.GetTypes(), .. typeof(SealedTypesTests).Assembly.GetTypes()];
        var bases = all
            .Select(t => t.BaseType)
            .Where(b => b is not null)
            .Select(b => b!.IsGenericType ? b.GetGenericTypeDefinition() : b)
            .ToHashSet();

        var open = app.GetTypes()
            .Where(t => t.IsClass && (t.IsPublic || t.IsNestedPublic))
            // A static class is abstract and sealed, so "not sealed and not abstract" leaves it out as well.
            .Where(t => !t.IsSealed && !t.IsAbstract)
            .Where(t => !t.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false))
            // Razor components are generated as open partial classes; migrations come from EF Core's scaffolder.
            .Where(t => !typeof(IComponent).IsAssignableFrom(t) && !typeof(Migration).IsAssignableFrom(t))
            // The entry point's class, and the class Razor generates for an _Imports.razor file.
            .Where(t => t.Name is not ("Program" or "_Imports"))
            .Where(t => !bases.Contains(t))
            .Select(t => t.FullName)
            .Order()
            .ToList();

        Assert.True(open.Count == 0, "Seal these classes (nothing derives from them):\n" + string.Join("\n", open));
    }
}
