using System.Globalization;
using Javbuddy.Services.Common;

namespace Javbuddy.Components.Shared;

/// <summary>Where the user left an <see cref="ActorPhotoGrid"/>: its measured layout and the part on screen, so the server
/// can render the same rows, at the grid's full height, before the browser has measured anything.
/// ActorPhotoGrid.razor.js saves it in a session cookie, for the last grid left.</summary>
public sealed record ActorPhotoGridView(JustifiedGridMetrics Metrics, double Top, double ViewportHeight)
{
    // Far beyond any real page; a number this large would overflow the layout's.
    private const double MaxPosition = 1e8;

    /// <summary>The view saved in <paramref name="cookieName"/> and its scope (<see cref="ActorPhotoGrid.ViewScope"/>), or
    /// null when there is none or it can't be one.</summary>
    public static (string Scope, ActorPhotoGridView View)? Read(IHttpContextAccessor? httpContextAccessor, string cookieName)
    {
        if (httpContextAccessor?.HttpContext?.Request.Cookies[cookieName]?.Split(':') is not [var scope, .. var values]) return null;

        var numbers = new List<double>();
        foreach (var value in values)
        {
            if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !(Math.Abs(number) <= MaxPosition)) return null;
            numbers.Add(number);
        }
        return numbers is [var width and >= 50, var headingHeight and >= 0, var sectionGap and >= 0, var tileHeight and >= 50, var top, var viewportHeight]
            ? (scope, new(new JustifiedGridMetrics(width, headingHeight, sectionGap, tileHeight), top, viewportHeight))
            : null;
    }
}
