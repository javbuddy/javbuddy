namespace Javbuddy.Services.Api;

/// <summary>The API's <c>skip</c>/<c>take</c> paging rules, for list routes returning <see cref="Page{T}"/>.</summary>
public static class ApiPaging
{
    public const int DefaultSkip = 0;
    public const int DefaultTake = 50;
    public const int MaxTake = 500;

    /// <summary>Applies the defaults (skip <see cref="DefaultSkip"/>, take <see cref="DefaultTake"/>) and checks the range. On failure,
    /// <paramref name="errors"/> holds one message per bad parameter, ready for a validation ProblemDetails.</summary>
    public static bool TryResolve(int? skip, int? take, out int resolvedSkip, out int resolvedTake, out Dictionary<string, string[]> errors)
    {
        resolvedSkip = skip ?? DefaultSkip;
        resolvedTake = take ?? DefaultTake;
        errors = [];
        if (resolvedSkip < 0)
        {
            errors["skip"] = ["skip must be 0 or more."];
        }
        if (resolvedTake is < 1 or > MaxTake)
        {
            errors["take"] = [$"take must be between 1 and {MaxTake}."];
        }
        return errors.Count == 0;
    }
}
