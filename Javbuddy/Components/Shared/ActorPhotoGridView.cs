using System.Globalization;
using Javbuddy.Services.Common;

namespace Javbuddy.Components.Shared;

/// <summary>Where the user left an <see cref="ActorPhotoGrid"/>: its measured layout and the part on screen, so the server
/// can render the same rows, at the grid's full height, before the browser has measured anything.
/// ActorPhotoGrid.razor.js saves it in a session cookie, for the last grid left.</summary>
public sealed record ActorPhotoGridView(JustifiedGridMetrics Metrics, double Top, double ViewportHeight)
{
    /// <summary>The view saved in <paramref name="cookieName"/>, or null when there is none or it is another
    /// <paramref name="scope"/>'s (<see cref="ActorPhotoGrid.ViewScope"/>).</summary>
    public static ActorPhotoGridView? Read(IHttpContextAccessor? httpContextAccessor, string cookieName, string scope)
    {
        if (httpContextAccessor?.HttpContext?.Request.Cookies[cookieName]?.Split(':') is not [var savedScope, .. var values]
            || savedScope != scope) return null;

        var numbers = new List<double>();
        foreach (var value in values)
        {
            if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number)) return null;
            numbers.Add(number);
        }
        return numbers is [var width, var headingHeight, var sectionGap, var tileHeight, var top, var viewportHeight]
            ? new(new JustifiedGridMetrics(width, headingHeight, sectionGap, tileHeight), top, viewportHeight)
            : null;
    }
}
