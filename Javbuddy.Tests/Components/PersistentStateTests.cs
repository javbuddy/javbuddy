using System.Reflection;
using Javbuddy.Components.Pages;
using Microsoft.AspNetCore.Components;

namespace Javbuddy.Tests.Components;

public class PersistentStateTests
{
    // These set the property to null once they have taken it, so a circuit's snapshot has nothing of it.
    private static readonly Type[] ClearedWhenTaken =
    [
        typeof(ActivityQueue), typeof(SettingsConnections), typeof(SettingsDeoVr), typeof(SettingsMetadata),
        typeof(SystemBackups), typeof(SystemStatus), typeof(SystemTasks),
    ];

    /// <summary>A circuit resumed after a long disconnect starts from a snapshot, which holds what the prerender handed over
    /// when the page was opened (docs/ui-guidelines.md, "Loading states"). CircuitResumeFlowTests checks it in a browser for
    /// most of these pages.</summary>
    [Fact]
    public void HandedOverData_IsNotTakenAgainOnACircuitResume()
    {
        var properties = typeof(Actors).Assembly.GetTypes()
            .SelectMany(t => t.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
            .Select(p => (Property: p, State: p.GetCustomAttribute<PersistentStateAttribute>()))
            .Where(p => p.State is not null)
            .ToList();

        Assert.NotEmpty(properties);
        Assert.Empty(properties
            .Where(p => p.State!.RestoreBehavior != RestoreBehavior.SkipLastSnapshot && !ClearedWhenTaken.Contains(p.Property.DeclaringType))
            .Select(p => $"{p.Property.DeclaringType!.Name}.{p.Property.Name}"));
    }
}
