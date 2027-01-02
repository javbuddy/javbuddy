using Javbuddy.Services.Tasks;

namespace Javbuddy.Services.Api;

/// <summary>The API's task identifiers: each task System &gt; Tasks shows, by its <see cref="IScheduledTask.Slug"/>.
/// The scheduler and the stored run history address tasks by display name, and the scheduler ignores an unknown one, so
/// this translates between the two.</summary>
public sealed class ApiTaskSlugs
{
    private readonly Dictionary<string, string> nameBySlug = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> slugByName = new(StringComparer.Ordinal);

    public ApiTaskSlugs(IEnumerable<IScheduledTask> tasks)
    {
        foreach (var task in tasks.Where(t => t.ShowInTasksUi))
        {
            if (!nameBySlug.TryAdd(task.Slug, task.Name) && nameBySlug[task.Slug] != task.Name)
            {
                throw new InvalidOperationException($"Tasks \"{nameBySlug[task.Slug]}\" and \"{task.Name}\" share the API slug \"{task.Slug}\".");
            }
            slugByName[task.Name] = task.Slug;
        }
    }

    /// <summary>Every slug, in alphabetical order.</summary>
    public IReadOnlyList<string> All => [.. nameBySlug.Keys.Order(StringComparer.Ordinal)];

    /// <summary>The task's name for <paramref name="slug"/>, or null when no task shown in System &gt; Tasks has it.</summary>
    public string? FindName(string slug) => nameBySlug.GetValueOrDefault(slug);

    /// <summary>The slug of the task named <paramref name="name"/>, which must be one shown in System &gt; Tasks.</summary>
    public string SlugOf(string name) => slugByName[name];
}
