using Javbuddy.Services.Common;

namespace Javbuddy.Services.Movies;

/// <summary>The rule for one of a movie's texts. <paramref name="Name"/> is what the metadata editor's service calls the
/// field. It can't have control characters; with <paramref name="OneLine"/> no line breaks or tabs either.</summary>
public sealed record MovieTextRule(string Name, int MaxLength, bool OneLine = true)
{
    /// <summary>Why the movie can't be given this text, as the rest of a sentence that starts with the field
    /// (<see cref="TypedText"/>), or null when it can. Spaces around it don't count. The text the movie has
    /// (<paramref name="saved"/>) is always fine: one from metadata can be longer.</summary>
    public string? Refuse(string? text, string? saved) =>
        text.TrimToNull() is not { } trimmed || trimmed == saved.TrimToNull() ? null
        : TypedText.RefuseLength(trimmed, MaxLength) ?? (OneLine ? TypedText.RefuseCharacters(trimmed) : TypedText.RefuseCharactersInLines(trimmed));
}

/// <summary>What a person or an assistant can save as a movie's texts. Metadata from javinizer-go, an .nfo or the r18.dev
/// dump isn't held to it.</summary>
public static class MovieTexts
{
    public const int MaxManualTitleLength = 300;
    public const int MaxTitleLength = 1_000;
    public const int MaxNameLength = 200;
    public const int MaxDescriptionLength = 20_000;

    public static readonly MovieTextRule ManualTitle = new("title override", MaxManualTitleLength);
    public static readonly MovieTextRule Title = new("title", MaxTitleLength);
    public static readonly MovieTextRule OriginalTitle = new("original title", MaxTitleLength);
    public static readonly MovieTextRule Studio = new("studio", MaxNameLength);
    public static readonly MovieTextRule Label = new("label", MaxNameLength);
    public static readonly MovieTextRule Series = new("series", MaxNameLength);
    public static readonly MovieTextRule Director = new("director", MaxNameLength);
    public static readonly MovieTextRule Description = new("description", MaxDescriptionLength, OneLine: false);

    /// <summary>The title the API and the pages show, which is always fine to send back as the title: the manual one while
    /// the movie has no other.</summary>
    public static string? ShownTitle(string? title, string? manualTitle) => title.TrimToNull() ?? manualTitle;
}

/// <summary>A field whose new text can't be saved. <paramref name="Problem"/> is the rest of a sentence that starts with the
/// field.</summary>
public sealed record RefusedMovieText(string Name, string Problem);

/// <summary>A metadata edit refused because of <see cref="Texts"/>; nothing was saved.</summary>
public sealed record MovieTextsRefused : OperationResult
{
    public MovieTextsRefused(IReadOnlyList<RefusedMovieText> texts)
        : base(false, string.Join(" ", texts.Select(t => $"The {t.Name} {t.Problem}"))) => Texts = texts;

    public IReadOnlyList<RefusedMovieText> Texts { get; }
}
