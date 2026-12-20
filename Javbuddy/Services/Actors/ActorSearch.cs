using System.Linq.Expressions;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;

namespace Javbuddy.Services.Actors;

/// <summary>The one predicate behind actor search and merge-candidate search.</summary>
public static class ActorSearch
{
    /// <summary>
    /// Actors whose name, either full-name order ("Hatano Yui" or "Yui Hatano"), Japanese name, R18.dev name or
    /// an alias contains <paramref name="term"/>. Case is ignored for ASCII only, as SQLite does.
    /// </summary>
    public static Expression<Func<Actor, bool>> Matches(string term)
    {
        var pattern = SqlLike.Contains(term.Trim());
        const string esc = SqlLike.EscapeChar;
        return a =>
            (a.FirstName != null && DbText.Like(a.FirstName, pattern, esc))
            || (a.LastName != null && DbText.Like(a.LastName, pattern, esc))
            || (a.FirstName != null && a.LastName != null
                && (DbText.Like(a.LastName + " " + a.FirstName, pattern, esc)
                    || DbText.Like(a.FirstName + " " + a.LastName, pattern, esc)))
            || (a.JapaneseNameKanji != null && DbText.Like(a.JapaneseNameKanji, pattern, esc))
            || (a.JapaneseNameKana != null && DbText.Like(a.JapaneseNameKana, pattern, esc))
            || (a.R18DevName != null && DbText.Like(a.R18DevName, pattern, esc))
            || a.Aliases.Any(al => DbText.Like(al.Name, pattern, esc));
    }

    /// <summary>The Actors list's text filter, over a loaded card: the display name, either Japanese name or an alias
    /// contains <paramref name="term"/>, ignoring case.</summary>
    public static bool MatchesCard(ActorCardModel actor, string term)
    {
        var search = term.Trim();
        return actor.DisplayName.Contains(search, StringComparison.OrdinalIgnoreCase)
            || (actor.JapaneseNameKanji != null && actor.JapaneseNameKanji.Contains(search, StringComparison.OrdinalIgnoreCase))
            || (actor.JapaneseNameKana != null && actor.JapaneseNameKana.Contains(search, StringComparison.OrdinalIgnoreCase))
            || (actor.Aliases != null && actor.Aliases.Any(al => al.Contains(search, StringComparison.OrdinalIgnoreCase)));
    }
}
