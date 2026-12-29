# Scenes, highlights and apexes

How a movie's scenes, highlights and apexes relate to each other and to the movie, how tags and actors move between them, and where each rule lives in the code. Read this before extending the scene editor (`ClipEditor`), the Scenes wall or Actor Detail's clip sections.

## The four entities

| Entity | Model | Time | Carries | Written to the file |
|---|---|---|---|---|
| Movie | `Movie` | the whole file (`MediaDurationSeconds`) | files, cast (`MovieActor`), tags (`MovieTag`), and its scenes, highlights and apexes | — |
| Scene | `Scene` (`Models/Scenes/Scene.cs`) | range `StartSeconds`–`EndSeconds`; a null end runs to the next scene's start, or the movie's end for the last one | title, actors (`SceneActor`), tags (`SceneTag`), favorite, hidden-from-overview | yes, as chapters |
| Highlight | `MovieHighlight` (`Models/Movies/MovieHighlight.cs`) | range `StartSeconds`–`EndSeconds`, end always set | title, actors (`HighlightActor`), tags (`HighlightTag`), favorite | no |
| Apex | `MovieApex` (`Models/Movies/MovieApex.cs`) | one point, `Seconds` | actors (`ApexActor`), tags (`ApexTag`), favorite | no |

All three belong to the movie directly (`MovieId`). There are no foreign keys between scenes, highlights and apexes: which scene a highlight or apex "is in" is computed from times each time it's needed, never stored. So moving or resizing a scene changes which highlights and apexes count as inside it — and so what rolls up into it and what they inherit — without touching their rows.

Each level stores only its **own** (explicit) tags and actors. Everything else a level shows — tags rolled up from inside it, actors and passed-down tags inherited from above it — is computed (and, for the wall, also stored as a cache: see below).

### Scenes partition the movie

Scenes may leave gaps but never overlap (`SceneRanges.Validate`, enforced by `MovieSceneService`), since chapter export needs non-overlapping ranges. Whatever adds scenes or changes their times holds `SceneEditLock` from reading the others to saving. `SceneRanges.ResolveEffectiveRanges` orders a movie's scenes by start (id as tiebreak) and fills each null end in, giving the **effective range** every other rule uses. An empty title displays as "Scene N", N being the position by start time.

### Highlights and apexes are independent of scenes

A highlight may overlap other highlights and cross any scene boundary (`HighlightRanges` lays overlapping ones out in timeline lanes). An apex may sit inside a scene or in a gap outside every scene. Neither one is moved, resized or deleted when a scene changes.

### Containment

| Relation | Rule | Code |
|---|---|---|
| Apex in scene | the scene whose effective range `[start, end)` holds it; an open end runs on; an apex exactly on a boundary belongs to the scene starting there | `ApexRanges.IsWithin` |
| Apex in highlight | the highlight's `[start, end)` holds it | `ClipRollup.ApexInHighlight` |
| Apex's **parent** highlight | the earliest-starting highlight holding it (ties by id) | `ClipActors.ParentHighlight` |
| Highlight starts in scene | `IsWithin` on the highlight's start; one starting in a gap after a scene with an explicit end starts in none | `ApexRanges.IsWithin` |
| Highlight overlaps scene | the ranges overlap; touching edges don't count | `ClipRollup.HighlightOverlapsScene` |

## Tags roll up

A scene or highlight shows, as grayed **implicit** tags, the explicit tags of what's inside it; the movie holds the explicit tags of all its clips.

```
Apex tag ──────► every highlight holding it ─┐
     └─────────► the scene holding it        ├─ shown grayed, computed (ClipRollup)
Highlight tag ──► every scene it overlaps ───┘
Scene / highlight / apex tag ──────────────────► the movie (MovieTag.FromClips, stored)
```

- **Not transitive.** A scene's implicit tags come from the explicit tags of the highlights overlapping it and the apexes in it — not from a highlight's own implicit tags. So an apex in a scene-crossing highlight reaches only the scene the apex is in.
- **Exact match.** A subtag rolls up as itself, even when the parent already has its parent tag. Filters still match a parent tag's subtags.
- **Explicit wins.** A tag a level holds explicitly isn't also listed as implicit there; the implicit chip names its sources ("From highlight 2, apex 3").
- **Removing undoes it.** Removing a tag from an apex, or deleting the apex, removes it from everything above — unless that level also holds it explicitly.

### Movie level: stored flags

The movie end of the roll-up is stored, because about ten readers use `MovieTag` (Movies grid and its filter, `MetaGenres`, `.nfo` sync and drift, Actor Detail). A `MovieTag` row has two flags:

- `IsExplicit` — metadata or hand-added. Rows that predate this column are explicit.
- `FromClips` — carried by one of the movie's scenes, highlights or apexes.

A row exists while either flag is set; every reader treats any row as the movie's tag. `ClipTagSync.RefreshAsync` recomputes `FromClips` from the clip tags; `ClipTagSyncService` runs it after every scene-tag, highlight and apex change (and scene delete) and then re-syncs `MetaGenres` and re-checks `.nfo` drift. The services report it as `MovieTagsChanged`, which `ClipEditor` turns into `OnMovieTagsMayHaveChanged` for the host.

- **Removing a movie tag a clip still carries** clears `IsExplicit` only; the tag stays, grayed, in `MovieTagsEditor` and on the Review card (no remove button there).
- **Adding a clip-only tag to the movie** sets `IsExplicit` on the existing row.
- **Metadata never promotes a clip-only row.** `TagNormalization.ApplyToMovieAsync` leaves the flags of rows the metadata lists alone, because clip tags come back as "metadata" twice: from `MetaGenres` on "Apply Rules to Library", and from an `.nfo` that lists them (the `.nfo` includes clip tags). A tag the metadata drops loses `IsExplicit`; the row stays if `FromClips`.
- **Tag merges** move highlight and apex tags with scene tags (`TagService.RepointClipTagsAsync`) and OR the flags together.
- **Self-heal.** `TagNormalization.ApplyToLibraryAsync` refreshes every movie with clip tags, so "Apply Rules to Library" fixes flags a missed write path left behind. It does so chunk by chunk, in the transaction that rewrites the chunk's movie and scene tags, so a pass stopped halfway leaves no movie with flags that don't match its clips.

## Tags can pass down (opt-in)

The other direction is opt-in, per tag link: a **↓ toggle** on a movie's, scene's or highlight's own tag (`MovieTag` / `SceneTag` / `HighlightTag.PropagatesDown`) makes the clips inside it **inherit** the tag. It always starts off.

```
Movie tag (explicit, ↓) ──► every scene, highlight and apex of the movie
Scene tag (↓) ────────────► the highlights starting in it, the apexes in it
Highlight tag (↓) ────────► the apexes in every highlight holding them
```

- **Direct, not transitive.** Each source reaches its clips by time, never through another clip, so an inherited tag goes no further. A scene tag reaches a scene-crossing highlight (it starts in the scene) but not the apexes of that highlight lying in the next scene.
- **Never rolls back up.** Roll-up and `ClipTagSync` read own tags only, so an inherited tag doesn't become implicit above or `FromClips` on the movie.
- **Only the movie's own tags pass down.** A clip-only `MovieTag` row can't, and clearing `IsExplicit` (removing it from the movie, or metadata dropping it) clears the toggle too.
- **Opting out.** A saved clip can exclude an inherited tag (`SceneTagExclusion` / `HighlightTagExclusion` / `ApexTagExclusion`): × on the inherited chip in its form, ↺ to inherit it again. It applies to that clip only and to every source. An exclusion nothing would pass down stays dormant and applies again if the tag is passed down later.
- **Own beats inherited.** A clip that also holds the tag itself shows its own chip, marked redundant.
- **Shown as inherited, never as the clip's own.** Rows, forms and wall cards draw inherited tags as muted, dotted **↳** chips (`InheritedTagChips`, `scene-wall-tag-inherited`) whose tooltip names the sources ("Inherited from scene 2, not added on this clip"); an own tag that passes down shows a ↓ after its name. A tag both inherited and rolled up shows once, as inherited, and an own tag the clip also inherits is marked redundant ("Also inherited from …").
- **Labels name own tags only.** An untitled apex's or highlight's label (cards, Movie Detail, the clip player and wall playlists) is built from its own tags; inherited ones show as chips and count in the filters.

`ClipTagInheritance` is the definition, computed per read for the editor (`ClipTree`). For the wall's filters the result is also stored (`SceneInheritedTag` / `HighlightInheritedTag` / `ApexInheritedTag`, excluded ones left out), kept by `ClipActorSync` through the same `Movie.ClipActorsStale` flag as the effective actors: `ClipActorStaleInterceptor` marks the movie when a link that passes down is added, removed or toggled, an exclusion changes, or a clip moves; the `ExecuteDelete` paths (`RemoveSceneTagAsync`, `RemoveTagFromMovieAndClipsAsync`) call `ClipActorStale.MarkAsync`. Tag merges OR the toggle into the surviving link and move exclusions; a replacement rule that repoints a scene or movie tag ("Apply Rules to Library", metadata ingestion) hands the toggle to the rule's target and copies the clips' opt-outs of the old tag onto it (copied, not moved, since a highlight tag or, on ingestion, a scene tag may still pass the old tag down).

## Actors flow down

```
MovieActor (cast) ──► scene: own actors, else the cast
        │
        └─► highlight: own actors, else those of the scene it starts in, else the cast
                 │
                 └─► apex: own actors, else its parent highlight's, else its scene's, else the cast
```

`ClipActors.Compute` gives each clip its **effective actors** (`EffectiveActors`: the actors, where they come from, and a label like "scene 2"). It is the only definition; the editor, Movie Detail and the cards compute from it directly.

The wall filters on a stored copy: `SceneEffectiveActor`, `HighlightEffectiveActor` and `ApexEffectiveActor` hold every clip's effective actors, written only by `ClipActorSync.RefreshAsync`, which recomputes one whole movie with `ClipActors.Compute` and applies the difference.

- **Stale flag.** `Movie.ClipActorsStale` marks a movie whose rows need recomputing. `ClipActorStaleInterceptor` sets it in the same `SaveChanges` as any tracked change that can alter effective actors (a clip added, deleted or moved; an own-actor or cast link added or removed; `MediaDurationSeconds`; an actor deleted). The three `ExecuteDelete` paths (scene, highlight, apex) call `ClipActorStale.MarkAsync` themselves.
- **Worker.** `ClipActorRefreshWorker` refreshes stale movies on startup and whenever `ClipActorRefreshSignal` fires, up to 100 movies per transaction. On Postgres that transaction locks its movies in id order, as every multi-movie save does, so the two don't deadlock (see "Concurrency" in [database-workflow.md](database-workflow.md)). The wall can lag an edit by a moment; Movie Detail and the editor never do, since they use `ClipActors` directly.
- **First fill and self-heal.** New movies start stale, and the migration made every existing movie stale, so the first start after upgrading fills the tables in the background. "Apply Rules to Library" marks every movie stale again (`TagNormalization.ApplyToLibraryAsync`), fixing rows a missed write path left behind.

- **Scenes inherit the cast.** A new scene, added or imported from chapters, gets no actors of its own, so its effective actors are the cast, and it passes the cast on to the highlights and apexes inheriting from it. Picking actors narrows it like any other clip; `SetSceneActorsAsync` replaces the set, and an empty set goes back to inheriting.
- **Own actors replace inherited ones**, so a clip can be narrowed to a subset. An empty own set means "inherit": a clip can't be set to "no actors" while the movie has a cast.
- **Inheritance follows changes.** Moving a clip, editing a scene's actors or changing the cast changes what it inherits, without touching any clip's own actors (the stored copy above is refreshed).
- **The A key** opens the Mark apex form with the previous apex's tags and its own actors (`ApexRanges.PreviousFor`); a previous apex with none of its own leaves the new one inheriting. The form also offers the previous apex's tags.
- **In the forms** (`ClipActorChips`, also the scene form), the inherited actors show dimmed and selected, labelled "Inherited from …", and follow the form's time. While inheriting, clicking a chip makes that actor alone the clip's own (picking, not unpicking); **Customize** copies all the inherited ones to remove some from; after that, chips toggle, and **Use inherited** goes back. `AddHighlightAsync` / `AddApexAsync` with no actors store none; `Update…` with an empty list clears to inherited, with `null` leaves them.

### Cast

`MovieActor` is the movie's cast, from metadata / the `.nfo` or the cast editor. It is the only pool scenes, highlights and apexes draw from: `SceneActor`, `HighlightActor` and `ApexActor` all have a `(MovieId, ActorId)` foreign key onto the `MovieActor` link, so an actor outside the cast can't be assigned (`SetSceneActorsAsync` and `ClipAssignments.ValidateActorsAsync` also refuse it up front).

- **Leaving the cast cascades.** Removing an actor from a movie's cast by any path (cast editor, the `MetaActresses` re-sync) deletes their `SceneActor`, `HighlightActor` and `ApexActor` rows for that movie — and they drop out of every inherited set.
- **Merging actors keeps them.** `ActorMergeService.MergeAsync` re-points the source actor's `MovieActor`, `SceneActor`, `HighlightActor` and `ApexActor` links onto the target (deduplicating where the target is already there).

## Actor tags

A tag for one actor within a movie or clip ("blonde"), as opposed to a tag for the whole movie or clip. They're ordinary `Tag` rows with `IsActorTag` set, kept out of every plain-tag path: the tag pickers, parent and merge candidates, the plain add paths (the services refuse them), and `TagNormalization` (metadata never resolves onto one, nor nests a plain tag under one). They nest one level like plain tags, within their own kind (a parent matches its subtags in the filters). Only `ActorTagService` adds them, per actor and level: `MovieActorTag`, `SceneActorTag`, `HighlightActorTag` and `ApexActorTag`, each pointing at the movie's `MovieActor` cast link and cascading with it.

- **Flow down, per actor.** `ClipActorTags` is the only definition: an actor's own tags at the nearest level win, in the order actors inherit (scene → movie; highlight → its scene → movie; apex → parent highlight → scene → movie). Own tags replace inherited ones, so a scene can say "brunette" over the movie's "blonde"; removing the last own tag inherits again. Removing an actor from a scene's, highlight's or apex's own actors (`SetSceneActorsAsync`, `UpdateHighlightAsync`, `UpdateApexAsync`) deletes their own tags on that clip with it, then `ClipTagSync` re-runs; so an actor with own tags is always one of the clip's own actors, and re-adding them starts without tags.
- **Roll up, per actor.** Like plain tags, only the explicit tags of what's inside count, not transitively: an apex's reach the highlights holding it and its scene, a highlight's the scenes it overlaps.
- **The movie gets no plain tags.** `ClipTagSync` ignores actor tags (a movie "tagged" hair › black says nothing the cast pills don't), so they never reach `MetaGenres`, the `.nfo` or Movie Detail's Genres; the Movies grid's actor-tag filter reads the actor-tag tables directly. A `MovieTag` link an earlier version gave an actor tag is dropped by the next `ClipTagSync` refresh (Apply Rules to Library, or any edit of that movie's clips); `ActorMergeService.MergeAsync` moves actor tags to the target. An unidentified performer (`Actor.PlaceholderMovieId`, added under Edit Cast for someone with no actor in the library) is a cast member like any other here, so scenes, highlights and apexes take them and their actor tags; **Identify...** on their page merges them into the real actor, which moves those tags.
- **Stored for the wall.** `ClipActorSync` also keeps `SceneEffectiveActorTag`, `HighlightEffectiveActorTag` and `ApexEffectiveActorTag` (`IsRolledUp` marks the ones only inside clips carry). `SceneWallFilter.ActorTagIds` filters on them, with `ActorIds` the same actor must have the tag; `MovieGridFilter.ActorTagIds` checks the movie's own rows at every level. Both filters' options come from `ActorTagOptions`.
- **Editing.** `ActorTagsEditor` (clip level under a scene's, highlight's or apex's edit form) picks tags with `TagSearchAdd` and applies at once, like the scene's actors and tags; Movie Detail uses `ActorTagPills` instead, pills under each cast member, editable under Edit Cast. Hovering an actor on a scene row in the editor, or on a scene or highlight card in "All scenes", opens `ActorTagHover`'s popover: where an inherited actor comes from and their tags (own and inherited, then the clip-derived ones grayed). It is a top-layer popover that `ActorTagHover.razor.js` (loaded once by `App.razor`) shows and places, so a card's overflow or a modal can't cut it off. `ClipTagSync` runs one refresh at a time (its own gate), since the stored-actor worker and an editor can refresh the same movie together. Actor tags are created and nested on Movies > Tags > Actor Tags, and can't be merged. A tag changes kind only outside any hierarchy: a plain tag becomes an actor tag while no scene, highlight or apex carries it, and leaves its movies' genres (a genre doesn't say which actor, and metadata skips it from then on); an actor tag goes back to plain only while unused.

## The editor

`ClipEditor` shows the three as a tree built by `ClipTree.Build`, each item once:

- a highlight under the scene it **starts** in, with "continues into scene N" when it reaches later scenes;
- an apex under its **parent highlight** (the one it inherits from), else directly under the scene holding it;
- what no scene holds under **Outside scenes**.

A scene's (or Outside scenes') direct highlights and apexes are listed interleaved by time (`ClipTree.InTimeOrder`): a highlight by its start, an apex by its moment.

Scene and highlight rows, and the scene and highlight edit forms, show their implicit tags grayed (`ImplicitChips`); highlight and apex rows show inherited actors grayed, and every clip row's own and inherited actor names open the actor-tag hover popover (`ClipActorNames` / `ImplicitChips`, fed the clip's `ActorTags`), as do Movie Detail's highlight cards. An explicit tag that would roll up anyway (`ClipRollup`'s `RedundantScenes` / `RedundantHighlights`, carried as `RedundantTags` on the tree nodes), an explicit movie tag that is also `FromClips`, and a highlight's or apex's own actors equal to what it would inherit get a `RedundantMark` badge in the scene / highlight / apex forms and Movie tags; removing the tag (or **Use inherited**) is the cleanup, there is no bulk action or migration. Rows and forms are `ClipHighlightRow` / `ClipHighlightForm`, `ClipApexRow` / `ClipApexForm` and `ClipSceneForm` (the forms are their own components so typing re-renders only the form); `ClipEditor` owns loading (all three lists after every change), the player bridge (`ClipEditor.razor.js`) and the M / Shift+M, H / Shift+H and A / Shift+A shortcuts.

## On the wall and Actor Detail

The Scenes wall and Actor Detail's clip sections (whose first cards the page loads together, `GetFirstPagesAsync`) use the same rules, in SQL (`ClipRollupQueries`):

| View | Tag filter and options | Actor and actress-attribute filters, options, card actors |
|---|---|---|
| Scenes | own + inherited + rolled up from highlights and apexes | effective (own, else the cast) |
| Highlights | own + inherited + rolled up from its apexes | effective (own, else inherited) |
| Apexes | own + inherited (the **Apex tag** filter) | effective (own, else inherited) |

`ClipRollupQueries` mirrors `ClipRollup` in SQL and reads the stored effective actors for `ClipActors`; `ClipRollupQueriesTests` checks both against the same cases as the pure helpers (`ClipCases`), running `ClipActorSync` first. Each containment rule is one indexed lookup (the latest scene starting at or before a point, the earliest highlight holding an apex) rather than a pairwise `NOT EXISTS`, and the filters use non-correlated `IN (…)`. The actress-attribute options read one appearance per cast link behind the stored rows, since age and cup size depend only on the movie.

## Naming untitled apexes and highlights

`ActorTagLabel.Format` builds `"Aika, Bea — Creampie, Squirt"`: the effective actor names, then the tag names, each list by name. An apex has no title, so its `DisplayLabel` is always this label, or "Apex" when it has neither. An untitled highlight's `DisplayTitle` (`HighlightRanges.DisplayTitle`) is this label, or "Highlight N" (its position by start time) when it has neither; a title always wins.

## Apex counts on scene and highlight cards

A scene or highlight card's diamond badge (`ApexCount`) counts the movie's apexes inside it: `IsWithin` the scene's effective range, or `[start, end)` of the highlight. The wall's **Contains an apex** and **Apex tag** filters use the same containment.

## Playback and navigation

| | Movie player (`VideoPlayerModal`) | Scenes wall, Actor Detail, Movie Detail's Scenes section (`ClipPlayerModal`) |
|---|---|---|
| Scene | seek to its start; drawn as a segment on the scrub bar and timeline | plays `[start, effective end)`; no effective end plays to the end of the file |
| Highlight | seek to its start; drawn on the lane-stacked highlight track (`HighlightSegments`) | plays `[start, end)`, with its own denser trickplay (`HighlightTrickplayService`) |
| Apex | seek to `ApexRanges.StartFor` — its lead-in before it, not before 0; drawn as a diamond (`ApexMarkers`), red when favorite | plays `ApexRanges.ClipFor`: its lead-in before to its tail after, cut at the movie's end |

- **Apex window**: an apex's lead-in and tail (`ApexWindow`, on `ApexItem.Window` and `ApexWallCard.Window`) are its own `MovieApex.LeadInSeconds` / `TailSeconds` where set (the apex form's **Plays** fields, whose **Now** buttons take the playhead's distance before or after the apex, `ApexRanges.OffsetFromPlayhead`), else the defaults from `ApexPlaybackSettingsService` (Settings > UI, or `ApexPlayback__LeadInSeconds` / `ApexPlayback__TailSeconds`; 5 s each by default). `ApexRanges.ValidateWindow` keeps a lead-in in 0–300 s and a tail in 1–300 s. The overrides are relative to the apex, so moving it keeps them. The apex's ±2 s hover preview (`ApexMediaService.HalfSpanSeconds`) doesn't follow the window. The wall card's picture is a screenshot (the `thumb` variant, a still of the frame the preview starts on) shown as a lazy `<img>`; the preview video is only added while the card is hovered. A card is never rendered with a `<video>` of its own just to show a still: a window holds hundreds of cards, and that many media elements stalled scrolling.

- **Grouping overlapping apexes (opt-in)**: an apex whose playback window overlaps the preceding apex or active group in the same movie can opt into `MovieApex.GroupWithPrevious` from `ClipEditor` (link button on `ClipApexRow` or checkbox in `ClipApexForm`). `ApexRanges.ComputeGroupAssignments` works out the groups (an opted-in apex joins the one before it while its clip starts at or before the group's end, so chains extend it), and `ApexGroupMaintenance` stores the result as `MovieApex.GroupLeaderId` (null for singletons and leaders, the leader's Id for followers) whenever apexes are added, edited or deleted, `ApexPlaybackSettings` is saved, and at startup (an `ApexPlayback__*` override can change between runs). For an add, edit, delete or grouping toggle, the regrouping runs in one transaction with the change. The opt-in itself is never cleared by this: an opted-in apex whose window no longer overlaps leaves its group and rejoins once it overlaps again (the row's link button stays pressed without a `G<n>` badge meanwhile); turning it on from the row's link button fails for an apex that doesn't overlap (the form's checkbox saves the opt-in either way, as a kept opt-in). Every view goes by the stored `GroupLeaderId` rather than re-checking overlap (`ApexRanges.Group` partitions by it, playing `ApexRanges.MergedClip`, i.e. `[min(start), max(end)]`), so the Scenes wall's SQL filters and counts, its cards and playlist, Movie Detail, the editor and Clip Export always agree. Grouped apexes are treated as one unit on the Scenes wall and Actor Detail (whole-group filtering via `ClipRollupQueries.ApexGroup*`, one card with `ApexCount`, combined actors/tags/title via `ApexGroup.DisplayLabel` / `ApexGroup.FormatTitle` and the leader's media), in wall and Movie Detail playlists, in Movie Detail's `All apexes` count/duration, and in Clip Export (`Apexes N-M`). The full movie player keeps individual apex diamonds and jump targets unchanged.

- **Apex countdown**: `ApexRanges.CountdownFor` gives the whole seconds left to the next apex ahead when it's within the configured length (Settings > UI, default 10 s, max 60); `ApexCountdown.razor.js` mirrors it.
- **Jump keys**: `MarkerJumps` gives the H / Shift+H targets (a highlight's start) and A / Shift+A targets (`StartFor` of an apex). In the clip player only markers inside the clip count, and a jump never leaves the clip. While the editor is open, H and A mark highlights and apexes instead, and Shift+H and Shift+A end them.
- **Clip-relative apexes**: `ApexRanges.WithinClip` shifts the apexes inside a clip so the clip player's track starts at 0.

## Exporting a clip

**Download clip**, the icon button in the header of a scene's, highlight's or apex's edit form (`ClipFormHeader` / `ClipDownloadButton`; existing clips only, and only with a local video and ffmpeg) saves that clip through the browser, losslessly, for an external tool such as a decensor or upscale pass. It downloads the clip as saved, not unsaved edits in the form.

- **Range**: the one the clip player plays, from the same helpers: a scene's effective range (`SceneRanges.ResolveEffectiveRanges`), a highlight's `[start, end)`, an apex's `ApexRanges.ClipFor` with its own or the default window; all cut at the end of the file. The source is the movie's main file (`MovieVideoFiles.FindMainAsync`, the primary version).
- **Stream copy** (`FfmpegClient.BuildClipCopyArguments`): video (not cover art) and audio streams are copied unchanged; subtitle, data and attachment streams are left out. A copy can only start on a keyframe, so the file starts at the keyframe at or before the clip's start (up to a few seconds early); the end is exact. `ClipExportService` reads the real start back from the output's length and names the file with it: `CODE - Scene 2 [hh-mm-ss - hh-mm-ss].mp4` (a scene's title, a highlight's title or "Highlight N", or "Apex N", by position).
- **Container** (`ClipContainer.For`, from the source's first video and audio codecs): WebM for VP8/VP9/AV1 with Opus/Vorbis, else MP4 for H.264/HEVC/AV1/VP9/MPEG-4 Part 2 with AAC/MP3/AC-3/E-AC-3/Opus/ALAC (or no audio), else Matroska (for example H.264 with FLAC, PCM or DTS audio). If the MP4 or WebM copy fails anyway (another audio track in a codec it can't hold), the copy is retried as Matroska.
- **Download**: `PrepareAsync` cuts the clip into `clip-exports/` under the image cache folder (as `.clip` files, which cache maintenance ignores) and hands back a random single-use token; the editor then opens `/downloads/clips/{token}` (`ClipExportEndpoints`), which streams the file and deletes it when the response ends. A clip nobody downloads, and anything a restart left behind, is deleted once it is an hour old: `ClipExportSweeper` runs `ClipExportDownloads.Sweep` at startup and every 10 minutes (and each export sweeps too). The image cache volume needs room for the largest clip while it's being downloaded: an export whose estimated size (its share of the source file) plus 512 MB isn't free fails with a message instead of filling the volume. One clip is cut at a time across the app; another waits its turn. Closing the editor mid-cut (the next movie on Review, closing the player) cancels it: ffmpeg is stopped and the temp file deleted. The copy is a stream copy and takes no ffmpeg gate, only its own slot (`ClipExportDownloads.ExportSlot`), so it never waits behind trickplay or scene detection.

## Removing scenes from the video

Movie Detail > **Tools > Remove scenes…** cuts whole scenes out of the video file to save space. You can also pick the footage outside scenes, when it's at least 10 seconds long. **This can't be undone:** the original file is deleted once the shortened one has been checked.

- **Keep only** selects scenes for you, by what the ones that stay have: an actor, a favorite, a highlight or apex, or a tag. With several choices picked, a scene stays when it matches any of them. What's in a scene's highlights and apexes counts too, as do tags it inherits from the movie, and a parent tag also keeps scenes with one of its subtags. It only replaces the selection; you can change it before removing anything. A scene without actors of its own is never selected by an actor choice, since it stands for the whole cast; the dialog says how many of those stay. Footage outside scenes has its own button. (`SceneKeepChoices`)
- **The video isn't re-encoded**, so it can only be cut at certain frames. A few seconds of a removed scene can remain at each cut; they never belong to a scene that stays.
- **Highlights and apexes** inside a removed part are deleted. A highlight that only reaches into one is shortened. Everything after a cut moves to its new time, and so do the file's chapters.
- **Subtitles** next to the video as `.srt`, `.vtt`, `.ass` or `.ssa` are adjusted, and those inside the file are cut with it. Other subtitle files (`.sub`, `.sup`, `.smi`) can't be adjusted; the confirmation names them.
- **The runtime** is set to the new length, in Javbuddy and in the movie's `.nfo`; nothing else in the `.nfo` changes. Where there was no runtime, none is added, and **Rescan** doesn't fill in the full one from javinizer-go while the file is the shortened one.
- **Checks before the original goes:** the new file must have the expected length and streams, it must keep the VR layout and Dolby Vision data stored in the file, it must start with the same frame, and playing across every cut must not leave a gap in the picture. If anything fails, or the file was replaced or changed in the meantime, the one that is there stays as it is.
- **Not possible** for a movie with several versions, a file that isn't MP4, M4V, MOV, MKV or WebM or has more than one video track, a symbolic link to a video stored elsewhere, and a file whose frame timestamps need **Repair Video** first.
- **System > Statistics** shows what removals save. Each finished one is recorded as a `CompletedSceneRemoval`, in the same transaction that moves the clips. It goes with its movie, and doesn't count while the movie has no file or one that is as long as before the removal (`SceneRemovalSavings`).

If Javbuddy is stopped in the middle, the next start finishes the job when the new file was already in place, and otherwise keeps the original. When the file can't be reached then, Javbuddy tries again every five minutes.

## Deleting things

| Deleted | Effect |
|---|---|
| Scene | its `SceneActor` / `SceneTag` rows and media go; highlights and apexes inside it stay, and count as in another scene or in none (the editor moves them); its tags leave the movie unless something else carries them |
| Highlight | its `HighlightActor` / `HighlightTag` rows and media go; its tags stop rolling up |
| Apex | its `ApexActor` / `ApexTag` rows and its screenshot and preview go; its tags stop rolling up |
| Cast member | their scene, highlight and apex actor links on that movie go (cascade), and they leave every inherited set |
| Tag | its movie and clip links go with it |

## Where the code lives

| Concern | Code | Tests |
|---|---|---|
| Scene CRUD, scene actors and tags | `Services/Scenes/MovieSceneService.cs`, `SceneRanges.cs` | `MovieSceneServiceTests`, `SceneActorsAndTagsTests`, `SceneRangesTests` |
| Highlight CRUD | `Services/Scenes/MovieHighlightService.cs`, `HighlightRanges.cs` | `MovieHighlightServiceTests`, `HighlightRangesTests` |
| Apex CRUD, time helpers | `Services/Scenes/MovieApexService.cs`, `ApexRanges.cs` | `MovieApexServiceTests`, `ApexRangesTests` |
| Tags up (computed) | `Services/Scenes/ClipRollup.cs` | `ClipRollupTests` (over `ClipCases`) |
| Tags down (opt-in; computed, stored for the wall) | `Services/Scenes/ClipTagInheritance.cs`, `ClipTagInheritanceService.cs`; stored by `ClipActorSync`; `Components/Shared/InheritedTagChips.razor` | `ClipTagInheritanceTests`, `ClipTagInheritanceStorageTests`, `InheritedTagChipsTests` |
| Actors down (computed) | `Services/Scenes/ClipActors.cs`; loading per movie in `ClipAssignments.LoadEffectiveActorsAsync` | `ClipActorsTests` (over `ClipCases`) |
| Movie tag flags | `Models/Movies/MovieTag.cs`, `Services/Scenes/ClipTagSync.cs`, `Services/Tags/{TagService,TagNormalization}.cs` | `ClipTagSyncTests`, `MovieTagFlagsTests`, `ClipTagMaintenanceTests` |
| Editor tree | `Services/Scenes/ClipTree.cs`; `Components/Shared/ClipEditor.razor`, `ClipEditorState.cs`, `ClipEditorActions.cs`, `ClipHighlightRow`, `ClipHighlightForm`, `ClipApexRow`, `ClipApexForm`, `ClipActorChips`, `ImplicitChips`, `RedundantMark` | `ClipTreeTests`, `ClipEditor{Scene,Highlight,Apex,Tree}Tests`, `ImplicitChipsTests`; E2E `ClipEditorFlowTests` |
| Wall and Actor Detail queries | `Services/Scenes/SceneWallQueryService.cs`, `ClipRollupQueries.cs` | `SceneWallQueryServiceTests`, `SceneWallQueryPlanTests`, `ClipWallFilterTests`, `ClipRollupQueriesTests` |
| Shared actor checks, untitled labels | `Services/Scenes/ClipAssignments.cs`, `ActorTagLabel.cs` | via the service tests |
| Actor merge | `Services/Actors/ActorMergeService.cs` | `ActorServiceTests`, `SceneActorsAndTagsTests` |
| Jump targets | `Components/Shared/MarkerJumps.cs` | `MarkerJumpsTests` |
| Clip export | `Services/ClipExport/{ClipExportService,ClipExportDownloads,ClipExportSweeper,ClipContainer,ClipExportNaming}.cs`, `Startup/ClipExportEndpoints.cs`, `Components/Shared/ClipDownloadButton.razor` | `ClipExportServiceTests`, `ClipExportDownloadsTests`, `ClipContainerTests`, `ClipExportNamingTests`, `ClipExportSweeperTests`, `ClipExportEndpointsTests`, `ClipEditorExportTests`, `ClipDownloadButtonTests` |
| Removing scenes from the video | `Services/SceneRemoval/{SceneRemovalService,SceneRemovalPlan,SceneKeepChoices,SceneRemovalFinisher,SubtitleRetimer}.cs`, `Components/Pages/MovieDetailSections/SceneRemovalModal.razor` | `SceneRemovalServiceTests`, `SceneRemovalPlanTests`, `SceneKeepChoicesTests`, `SubtitleRetimerTests`, `SceneRemovalModalTests` |
