using System.Text;
using Javbuddy.Services.Tasks;

namespace Javbuddy.Services.Api;

/// <summary>The API's stable task identifiers: each task System &gt; Tasks shows, by a slug made from its name
/// ("Library Rescan" → "library-rescan", "r18.dev Dump Import" → "r18dev-dump-import"). The scheduler addresses tasks
/// by display name and ignores an unknown one, so a slug is checked against the registered tasks here.</summary>
public sealed class ApiTaskSlugs
{
    private readonly Dictionary<string, string> nameBySlug = new(StringComparer.Ordinal);

    public ApiTaskSlugs(IEnumerable<IScheduledTask> tasks)
    {
        foreach (var task in tasks.Where(t => t.ShowInTasksUi))
        {
            var slug = ToSlug(task.Name);
            if (!nameBySlug.TryAdd(slug, task.Name) && nameBySlug[slug] != task.Name)
            {
                throw new InvalidOperationException($"Tasks \"{nameBySlug[slug]}\" and \"{task.Name}\" share the API slug \"{slug}\".");
            }
        }
    }

    /// <summary>The task's name for <paramref name="slug"/>, or null when no task shown in System &gt; Tasks has it.</summary>
    public string? FindName(string slug) => nameBySlug.GetValueOrDefault(slug);

    /// <summary>Lowercase ASCII letters and digits, with each run of spaces, hyphens or underscores as one hyphen; any
    /// other character (".", accents) is dropped.</summary>
    public static string ToSlug(string name)
    {
        var slug = new StringBuilder(name.Length);
        var pendingHyphen = false;
        foreach (var c in name.ToLowerInvariant())
        {
            if (c is (>= 'a' and <= 'z') or (>= '0' and <= '9'))
            {
                if (pendingHyphen && slug.Length > 0) slug.Append('-');
                pendingHyphen = false;
                slug.Append(c);
            }
            else if (char.IsWhiteSpace(c) || c is '-' or '_')
            {
                pendingHyphen = true;
            }
        }
        return slug.ToString();
    }
}
