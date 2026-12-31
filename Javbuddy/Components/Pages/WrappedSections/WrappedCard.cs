using Javbuddy.Services.Statistics.Wrapped;
using Microsoft.AspNetCore.Components;

namespace Javbuddy.Components.Pages.WrappedSections;

/// <summary>One card of the yearly recap, drawn on a fixed canvas that the page scales to the window: 1120 by 630, or 390 by
/// 780 when <see cref="Tall"/>. The styles are in <c>Wrapped.razor.css</c>, with class names that start with wr-, which is how
/// saving a card as an image finds them.</summary>
public abstract class WrappedCard : ComponentBase
{
    [Parameter, EditorRequired] public WrappedYear Recap { get; set; } = default!;

    [Parameter] public bool Tall { get; set; }

    protected static string Px(double value) => FormattableString.Invariant($"{value:0.#}px");

    protected static string Percent(double share) => FormattableString.Invariant($"{share * 100:0.##}%");

    protected static string Hours(double seconds) => Services.Playback.WatchTimeFormat.Format(seconds);
}
