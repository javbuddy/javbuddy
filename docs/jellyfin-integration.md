# Jellyfin Integration

Jellyfin is used, read-only, for one thing: the **"Open in Jellyfin" links** on a movie's page (and in the clip player) and on an actor's page. Everything else — ownership, metadata, playback, trickplay — comes from the local library (`docs/local-library-format.md`). Verified against `Services/Jellyfin/JellyfinClient.cs`, `Services/Tasks/JellyfinLinkSyncTask.cs` and `Components/Pages/MovieDetail.razor`.

## What it does

- **Movie link**: a movie is looked up by its code across the whole Jellyfin server (`JellyfinClient.LookupMovieAsync`, a single `/Items?searchTerm=…` request for Movie items). Jellyfin's search is a substring match on the name and original title, so `ABP-123` also returns `ABP-1234 …`: only an item whose file path, name or original title has the code as a whole token (`JellyfinMetadataMapper.FindMatch`; a path match wins) is stored as `JellyfinItemId`/`JellyfinServerId`, otherwise none is. `MovieDetail.razor` then shows an "Open in Jellyfin" badge built from `JellyfinClient.GetWebUrlAsync`. The lookup runs when a movie is added, on a rescan and in the background (below).
- **A match never changes the movie's status.** Whether a movie is Got comes only from the local library, so a Jellyfin match neither marks a movie Got nor keeps one Got after its files are gone.
- **Actor link**: `JellyfinLinkSyncTask` looks an actor up by name and stores `JellyfinPersonId` and `JellyfinServerId` (the person's own `ServerId`, else the server id read once per scan), which the actor page uses for its "Open in Jellyfin" badge. The same task fills in `JellyfinServerId` for linked actors missing one. Pages never contact Jellyfin: `GetWebUrlAsync` builds the URL from the stored ids only and returns null when no server id is stored.
- **Background sync**: `JellyfinLinkSyncTask` (default every 6 h, `Jellyfin__LinkSyncIntervalHours`) looks up every Got movie and every actor that isn't linked yet (not a Missing movie, which has no file for Jellyfin to know, nor an unidentified performer, which has no real name to look up). An already linked movie or actor isn't checked again; a movie's own **Rescan** looks it up again and replaces the link when it finds a match.
- **Clearing a wrong link**: when a Rescan finds no match, it reads the linked item by its id (`JellyfinClient.GetLinkedItemAsync`), because the search alone proves nothing: it doesn't cover file paths, so it misses an item whose title lacks the code. The link is cleared only if that item carries the movie's code just as part of a longer one (`ABP-1234` for `ABP-123`, `JellyfinMetadataMapper.IsAnotherMovie`), or if Jellyfin answers that it no longer exists. Only letters in front (`XABP-123`) can also be a site's name glued on, so they count only when Javbuddy has a movie with that longer code and a file. It stays in every other case: Jellyfin is off, unreachable or refuses the API key, an answer is incomplete, a library scan is running, another server answers than the one the link was made on, the item is gone while the movie's library root is offline in Javbuddy, a "gone" answer isn't Jellyfin's own or comes with a user's access token instead of an API key (that user may just not see the item), or the item has the code in another spelling or no recognizable code. Rescan says so when it cleared the link, and the background sync looks the movie up again at its next run.
- **Back-off**: one Jellyfin doesn't have is looked up again after one interval, then after twice as long each time, up to 7 days (`JellyfinCheckedAt`/`JellyfinRetryAt` on both). A failed request doesn't count as a miss, and three in a row stop the run. The next run looks sooner when something changed: a movie's file went away and came back or the movie was rescanned; an actor was renamed, got a kanji name or an alias, or one of their movies was linked.

## What it is not used for

- **Ownership / the Got status** — the local library scan decides it.
- **Library selection** — there is none; lookups search the whole server.
- **Metadata** — descriptive and technical info come from the local `.nfo`/video file or javinizer-go.
- **Trickplay** — scrub-bar previews are generated locally (Settings → Metadata → Trickplay); Jellyfin's are no longer used as a fallback.
- **Telling Jellyfin to rescan** — after a torrent is sorted or chapters are written into a file, Jellyfin picks up the change on its own schedule. Javbuddy never writes to Jellyfin.

## Settings

Base URL, external URL, API key and the enable switch live on Settings > Connections > Jellyfin, with the usual env-var-or-DB pattern (`docs/configuration.md`).
