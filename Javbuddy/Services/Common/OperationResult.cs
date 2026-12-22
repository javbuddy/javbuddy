namespace Javbuddy.Services.Common;

/// <summary>The outcome of an operation with nothing to return but success or an error message — what each
/// service used to declare its own identical record for.</summary>
public record OperationResult(bool Success, string? ErrorMessage = null)
{
    /// <summary>The refusal's message when somebody or something else changed the movie first.</summary>
    public const string ChangedElsewhereMessage = "This movie was changed elsewhere in the meantime, so nothing was saved. Reload it and try again.";

    /// <summary>True when the change was refused because the movie was changed elsewhere since it was read.</summary>
    public bool IsConflict { get; init; }

    public static OperationResult ChangedElsewhere(string error = ChangedElsewhereMessage) => new(false, error) { IsConflict = true };
    public static OperationResult Ok() => new(true);
    public static OperationResult Fail(string error) => new(false, error);
}
