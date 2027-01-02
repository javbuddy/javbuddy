# MCP tools

What an AI assistant can do through Javbuddy's MCP server. How to turn the server on, connect an assistant and what to know about security is in the configuration reference, under [MCP server](configuration.md#mcp-server).

## What you can ask

Ask in your own words; the assistant picks the tools. For example:

- **"Which movies on my wanted list are already out?"** It asks for the wanted movies released up to today, which takes one call. The server doesn't tell it the date, so the assistant has to know which day it is.
- **"Which movies have an `.nfo` file that doesn't match Javbuddy?"** It lists them by the difference last recorded, so run a library rescan first to have it up to date.
- **"How big is my library, and what takes the most space?"** The same figures as on **System > Statistics**, such as the largest movies, the space each library takes and what removing scenes has freed.
- **"What could I delete to free 200 GB?"** It goes through the same movies as the **Cleanup** page, largest first, and adds up their sizes. Your favorite movies are among them, and marked. It only makes the list: you delete the files on the Cleanup page. It can snooze the movies you want to keep for now.
- **"Which studios do I have the most movies from?"** It also works for genres and video codecs.
- **"Show me my favorite scenes with the tag Rooftop."** The same works for highlights and apexes, for an actor, and for movies.
- **"Fetch the metadata of ABCD-123 and show me what differs. Then take only the release date and the cast."** Fetching changes nothing. Only the fields you choose are applied.
- **"Do I have ABCD-123, ABCD-124 or ABCD-125?"** It can check up to 500 codes at once.
- **"What is downloading, and how long will it take?"**
- **"Which finished downloads can be sorted, and what do the others need from me?"** It sees the same checks as **Activity > Queue**. With [`Mcp__AllowDestructive=true`](configuration.md#mcp-server) it can also have the movie of a finished download looked up, and sort the ones that are ready.
- **"Which new tags are waiting for my review?"**
- **"Why does no import add the tag Rooftop any more? Let it through again."** It lists the names metadata may not add as tags and the ones replaced with another tag, and can remove such a rule.
- **"Rescan my library and tell me when it's done."** It starts the task and then looks at that task alone until the run has ended.
- **"Which of my movies haven't I watched yet, and what did I watch in May?"** Only when you allow it: this needs [`Mcp__AllowWatchHistory=true`](configuration.md#mcp-server). Without it, no tool says what was watched.
- **"Add the actor Jane Example."** It takes only the name and looks nothing up. Movies that already credit the name are linked.
- **"Which releases of Jane Example am I missing?"** This needs the r18.dev dump, as does looking up a release and the others of its series.

Some things have no tool, so you do them in the web UI:

- settling what keeps a finished download from being sorted: choosing its files, merging VR parts, editing its metadata, or telling two actors apart (whether two names are the same person can be settled with an alias, see below);
- trying a failed lookup or a failed sort again, and taking a sort out of the queue;
- adding and editing scenes, highlights and apexes;
- creating, editing and assigning actor tags (the tools can only list them and filter movies and clips by them);
- uploading files from your computer (the [JSON API](configuration.md#public-api) can upload an actor's photos and portrait, but no pictures of a movie; for a folder of photos, there is a [prompt](#the-prompt-for-uploading-photos));
- deleting a movie's folder, and writing Javbuddy's metadata into a movie's `.nfo` file (the JSON API can do both), or editing that file yourself;
- changing settings and restoring a backup.

## How the tools answer

- Each result starts with one line that says what was done or what now holds, followed by the JSON. In that line, names are shown on a single line and cut to 100 characters, and sizes are in decimal units (1 TB is 1,000,000,000,000 bytes), like the byte counts in the JSON. The JSON keeps the whole names.
- The list tools return at most 100 items a call (25 unless `take` says otherwise), smaller pages than the JSON API's 500, so one result fits in the assistant's context. `get_actor_photos` pages an actor's photos the same way, and `search_releases` returns the 50 releases with the most seeders along with how many Prowlarr found.
- `search_releases` helps to check a release before grabbing it:
  - It says once whether the movie is already owned (`movieStatus`) and which downloads of it are active (`activeDownloadIds`, the ids in `get_download_queue`, newest first). A download counts as active when it is in the queue without an error.
  - Each release has the code found in its title (`parsedCode`), whether that is this movie's (`matchesMovie`) and its `resolution`: `2160p` (also for 4K and UHD), `1080p` (also for FHD), `720p` or `480p`. Each is empty (`null`) when the title doesn't say. When a title has several codes, the first one counts. The first line says how many of the releases name the movie.
- `get_download_queue` says for each finished download whether it can be sorted into the library (`sortState`), with or without `Mcp__AllowDestructive=true`. It shows what Javbuddy found at its last check and starts none:
  - `notLookedUp`: nobody has looked up its movie. **Get finished downloads ready** in **Settings > Automatic sorting** does that by itself, except for torrents you added to qBittorrent. For those, press **Look up** in **Activity > Queue**, or have the assistant use `look_up_download`.
  - `lookingUp`: javinizer-go is looking it up.
  - `ready`: every check passes.
  - `needsYou`: `sortQuestions` lists everything you have to settle first, most of it in **Activity > Queue**, or says why the sort failed. If it asks whether two names are the same person and they are, what settles it depends on your actors. The assistant is told to ask you first.
    - One of the names is an actor and the other isn't: `add_actor_alias` gives that actor the other name.
    - Both are actors: `merge_actors`, which needs `Mcp__AllowDestructive=true`, or **Same person** in the web UI.
    - Neither is: answer it yourself in **Activity > Queue**.

    Javbuddy checks the download again in the background a few seconds after an alias is added or removed, also in the web UI. If it is ready then and **Sort them when every check passes** is on in **Settings > Automatic sorting**, Javbuddy sorts it by itself, even without `Mcp__AllowDestructive=true`, and deletes the download afterwards if **Delete downloads after sorting** is on.
  - `unavailable`: it couldn't be checked, for example because javinizer-go can't be reached, or hasn't been since Javbuddy started. Opening **Activity > Queue** has it checked. If `sortQuestions` says that its movie isn't looked up, the lookup itself couldn't start, and there is nothing to check yet: press **Look up** there.
  - `queued` or `sorting`: it is in the sort queue.
- `look_up_download` has the movie of a finished download looked up, as **Look up** in **Activity > Queue** does, so that it can be sorted. A torrent you just took over needs this. It needs `Mcp__AllowDestructive=true`, like `sort_download`, because it is only of use with it.
  - It only works while `sortState` is `notLookedUp`. Any other download is left as it is, so nothing you chose on its sort page is lost, and the error says its state. That includes `unavailable` after a lookup that couldn't start: press **Look up** yourself to try again.
  - It moves no files and answers as soon as the lookup has started; `get_download_queue` shows how it ends. If you have automatic sorting on, Javbuddy may then sort the download by itself, as it does after **Look up**.
- `sort_download` sorts one download, as **Quick sort** in **Activity > Queue** does. It needs `Mcp__AllowDestructive=true`.
  - It checks the download again first. If it isn't ready, nothing is moved or queued, and the error lists everything that is open. It never starts a lookup, except when part of a pack was sorted in javinizer-go itself: Javbuddy then has the rest looked up as soon as it notices.
  - Your settings decide how it is sorted, and the answer says what they came to: `destination` is the name of the library folder, `keepsSeeding` means that the library gets copies because the torrent has a seeding goal, and `deletesDownload` means that **the torrent and its downloaded files are deleted afterwards**.
  - A `warning` says that the movie is in the library already, that its indexer is one you left to yourself, that you added the torrent to qBittorrent, that you took it out of the sort queue before, or that its sort page is open. Automatic sorting leaves such downloads to you; here you asked for it, so it is sorted all the same. The warning comes whether or not automatic sorting is on.
  - A video that is in the library already isn't replaced. The new one is added next to it, or the sort fails if its file name is taken. The `.nfo` file in the movie's folder may be rewritten, and a landscape `poster.jpg` there is [replaced with a portrait crop](local-library-format.md#landscape-posters).
  - It answers as soon as the sort is queued. Until it is done, `get_download_queue` shows how it stands; then it is in `get_download_history`.
- A tool that takes `actorName` says in its first line which actor it found, with the id.
- `list_movies` takes a studio or genre as `list_filter_options` lists it: a studio's whole name, in any case, or a genre's, which is `Parent##Name` for a subtag. One that no movie has is an error that names up to five similar ones. Each comes with the number of movies `list_movies` finds for it without another filter. `list_filter_options` lists the video codecs too, but no tool filters by them; in the JSON API, `codecs` in the filter of `POST /movies/query` takes them.
- `browse_catalog` and `list_discovery_candidates` answer with an empty list when the studio or genre filter finds nothing. The first line then says so, and names up to five similar ones from the catalog or from the new releases. It doesn't when only the combination of filters finds nothing.
- Each movie `list_movies` returns has its size, runtime, `.nfo` drift and whether it is downloading. A downloading movie's `status` is still `wanted`. The `.nfo` drift, also as the filter `nfoDrift`, is the one last recorded; `get_movie_nfo_status` looks at the file itself.
- `list_cleanup_queue` lists the movies the **Cleanup** page would go through, in the same order: the ones you own that are neither snoozed nor blacklisted. A favorite actor's movies are left out, unless you ask for the movies of one actor. Your favorite movies are in the queue, as on the page: `isFavorite` marks them, and the summary says how many of the movies it returned are favorites.
  - `order` is `largest` or `oldest`, by the date in `addedAt`. Movies with the same size or date come by id. The page's other two orders aren't offered.
  - `cumulativeSizeBytes` is the size of the queue from its start up to and including that movie, also on a later page. `totalSizeBytes` is the size of the whole queue. A movie whose size isn't known has an empty `sizeBytes` (`null`) and counts as 0.
  - `castNames` has at most 10 names, as the page shows them; `castCount` says how many there are. `get_movie` doesn't cut the cast, but leaves out an identified actor linked to the movie whom its cast text doesn't name.
  - It changes nothing, and a review you have under way on the page stays as it is. `review_movie` can snooze or blacklist a movie. The queue then moves up, so list again from the start, or lower `skip` by the number of movies taken out. No tool deletes the files of a movie: `delete_movie` only removes the movie from Javbuddy.
- `sceneCount` in `list_tags` counts the scenes with the tag itself. `find_clips` can find more: also scenes that have the tag passed down from the movie, or from a highlight or an apex, and scenes with one of its subtags. It leaves out scenes hidden from the Scenes overview, which `sceneCount` counts.
- `list_tag_rules` lists the rules of **Movies > Tags**, under Ignored Tags and Replacement Rules. `remove_tag_rule` removes one, by its `kind` and `ruleId`; an ignored name and a replacement can have the same `ruleId`.
  - A rule is for a whole name, never a pattern. `matchMode` says whether its case counts: `exact` or `caseInsensitive`. `query` looks in the rule's name, in the name of the tag a replacement adds and in that tag's parent.
  - Removing a rule only affects metadata read from then on. Tags already taken off movies don't come back by themselves, but the next import of a movie's genres can add them. A rescan is only enough for a movie without genres whose metadata didn't come from its library folder. For any other movie, fetch the metadata and apply the field `genres`. A tag that was merged away isn't restored: an import that names it creates it anew.
  - Something else can still keep the tag away: another rule for the same name, or the setting that ignores names in a non-Latin script, which isn't in the list.
  - No tool adds a rule by itself. `ignore_tags` and `merge_tags` can make rules, and creating a tag takes its name off the ignore list.
- `list_tasks` with a task's `slug` returns only that task and its last two runs. Its JSON stays under 2 KB with a normal history. Without it, the answer has every task and the last 30 runs. A wrong slug, here and in `run_task`, is an error that lists the right ones.
- `get_catalog_release` also lists the newest 10 other releases of the same series (`related`), each with its library status, and says how many there are in all (`relatedTotal`). A release without a series has none.
- `get_library_statistics` returns the figures of one tab of **System > Statistics** (`area`), in the field named after it:
  - A list has at most 10 entries, the first ones the page shows. The figures behind the charts over time are left out, and so is where in a movie the apexes fall.
  - Wanted movies count too in `moviesVr` and `moviesFavorite`, in the top studios, labels, series, directors, movie tags and tag pairs, in the actors by movies, in `ageAtRelease` and `byMovieCount`, and for the oldest and newest release. So `newestRelease` can be a movie you don't have yet.
  - `tagCount` includes the actor tags, which `list_tags` leaves out and `list_actor_tags` lists.
  - Percentages are left out too, because the numbers they come from are there. An average of nothing is empty (`null`).
  - Library folders have the names `get_disk_space` gives them, such as `Library 2`. `Other` stands for movies in none of the configured folders.
  - The figures are computed again once they are more than 5 minutes old. `computedAt` says when that was, so a movie you just added may not be counted yet.
- With [`Mcp__AllowWatchHistory=true`](configuration.md#mcp-server), three tools say what was watched in Javbuddy's own players. Without it, `get_watch_history` isn't offered, and the two arguments are refused with a message that names the setting.
  - `get_watch_history` lists the plays, newest first. A play is what the Watched tab counts as one: five minutes of a movie or half of it, or half of a clip. `startedAt` is in UTC, while the days in `from` and `to` are the server's, like the months on that tab (see `TZ` under [Container](configuration.md#container)). `title` is the movie's, also for a clip. A deleted movie's plays stay, with its code and an empty `movieId`.
  - With `actorId`, it lists the plays that count for that actor in the statistics: movies with them in the cast, and the clips they are in.
  - `list_movies` with `watched` `true` finds the movies with at least one play, of the movie or of one of its clips, and with `false` all the others.
  - `get_library_statistics` with the area `watched` has the figures of the Watched tab. Its `moviesWatched` can be lower than what `list_movies` finds, because it only counts movies with a file, and not those of which only a clip was played. Its times also include what was too short for a play.
  - While the watch history is switched off, each of them says so (`watchHistoryNote`) and still goes by what was recorded before.
- An argument with a fixed set of values (a movie's status, a sort, a clip kind, a content type, ...) lists them as an `enum` in the tool's input schema, spelled as in the JSON API (`wanted`, `got`, `mostUsed`). The server also takes them in another case.
- An argument a tool doesn't have:
  - A tool that makes changes refuses the call when the name is almost right, and changes nothing. The error names the arguments it may have meant: "create_tag has no parentId; did you mean parentTagId? If not, leave it out." Only arguments that weren't sent are named. If the name most likely repeats one that was, because all it resembles were sent or a required one was, the call isn't refused.
  - In every other case it is ignored and named at the end of the first line. What n8n's AI Agent adds to every call, such as `toolCallId`, isn't mentioned.
- A tool that changes a movie or an actor answers with a short state, not with everything `get_movie` and `get_actor` give. For an actor, that is the id, the name, the marks (`isFavorite`, `isRetired`, `isTransgender`, `isPlaceholder`) and the link, and what the tool changes: `update_actor` has the new value of each edited field (`fields`) and the aliases, the two alias tools the aliases, the two portrait tools the picture (`imageUrl`, `hasUploadedPortrait`), and `merge_actors` the profile fields it filled from the merged actor (`fields`), the aliases and the number of movies.
- A write says what it really changed:
  - `bulk_update_movies` gives `changed`, `addedTagIds` and `removedTagIds` for each movie. Sending the `addedTagIds` as `removeTagIds` undoes the adding. Tags taken off can only be added again once they are approved, and then no longer pass down to the movie's clips.
  - `apply_movie_metadata` lists the fields that changed (`applied`) and the others (`unchanged`). A field the fetch has nothing for keeps its value.
  - `add_movie` and `add_discovery_candidate` add a movie as `wanted`, or as `got` when its library folder already has a video of it. They say which, and whether metadata was found and where (`metadataFound`, `metadataSource`, `metadataError`), and `rescan_movie` why javinizer-go wasn't asked (`metadataSkipped`). For a movie that was already in the library, `metadataFound` is false because nothing was looked up. When another call is just adding the movie, the second one waits until it has been looked up; after 30 seconds it answers anyway, with a `warning`.
  - `add_actor` and `add_actor_alias` say how many movies they linked (`linkedMovies`). When another actor has the name, as their name or an alias, the error has that actor's id. Adding a deleted actor again makes a new one: the movies that still credit the name are linked again, but the old profile, aliases and photos are gone.
  - `ignore_tags` and `delete_tag` say for each tag how many movies and scenes it came off (`movieCount`, `sceneCount`), and `merge_tags` how many had it, those that already had the target included. They are counted as in `list_tags`, so you can look there first. In the first line, a movie or scene that had several of the tags counts once. Highlights and apexes lose the tag too, but aren't counted.
  - Creating the tag again doesn't put it back on anything. `ignore_tags` and `delete_tag` return `movieIds` for that, the movies that had the tag themselves, not only through a clip: at most 200 for each tag, the lowest ids first. Create the tag, which also takes its name off the ignore list, and give its new id and these ids to `bulk_update_movies`. It can't be put back on scenes this way. For a subtag, give its parent too. `merge_tags` returns no ids, because the movies have the other tag afterwards. What `list_movies` lists for a tag before the merge isn't the same: it also has movies that only have a subtag.
  - `ignore_tags` also says which tags it skipped and why, `untag_movie` whether the movie's clips still carry the tag (`stillFromClips`), and `reset_actor_portrait` whether there was a portrait to remove (`changed`).
  - `set_movie_status`, and `bulk_update_movies` for each movie when it sets a status, give a `warning` when a library rescan would set the status back, also when the movie already had it. A movie without files goes back to `wanted`, unless the rescan finds its folder or can't read the library. A movie with files goes back to `got` if they are still there.
  - `grab_release` gives the download's id (`downloadId`). It also has a `warning` when the title names another movie, or when the movie was already owned or downloading. It sends the release all the same, because titles are often wrong and you may want a second version.
  - `take_over_torrent` says whether the movie was newly added (`added`), and its first line whether as `wanted` or `got`. When the torrent was already sorted, it says so, and `sortedAt` is set. When the torrent already follows a download of another movie than the code's, a `warning` names that movie and nothing is changed. A pack counts for each of its movies, but not for one that was left out of the sort.
  - A movie that had been deleted from the library can be added again, and then leaves `get_deleted_movies`. `add_movie`, `add_discovery_candidate` and `take_over_torrent` say when it had been deleted (`deletedAt`, in UTC), and so does their first line. To know before adding, use `check_codes`: its `status` is then `deleted`. `lookup_movie` gives the same `status`, but only when it finds the release.
- `lookup_movie` and adding a movie can differ: a lookup asks the imported r18.dev dump first and then javinizer-go, while adding reads the movie's library folder first and then asks javinizer-go.
- `lookup_movie` takes the same codes as `add_movie`, and refuses any other text with the same error.
- Texts an assistant saves have limits, which are in the descriptions of the arguments. They can't have control characters. Only a movie's description can have line breaks and tabs, and an alias can't have a comma or a semicolon. The API checks the same, and so do the **Edit Metadata** dialog and the album and alias forms in the web UI. Imported metadata can be longer, and stays as it is when another field is changed.
- Errors come back to the assistant as tool errors with a plain message, with server paths removed. The message also names what the error points at, such as the id of the album or tag a name clashes with ("(albumId 12)") or the invalid arguments.

## The prompt for uploading photos

A prompt is a ready-made request that you start yourself in your assistant's app; the assistant can't start it. The server has one, `upload_actor_photos` ("Upload photos to an actor"), for putting a folder of images and clips from your computer into an actor's gallery. It is always offered, and by itself it changes nothing.

| Argument | Needed | What it is |
|---|---|---|
| `actor` | yes | The actor's name. |
| `folder` | yes | The folder on your computer. Its subfolders are left out. |
| `album` | no | The album's name. If there is none with that name, the assistant creates it. Without it, the photos go into no album. |

The assistant finds the actor and the album, tells you how many files it found, asks you for `Api__Key` and runs the upload. Afterwards it checks that all photos arrived. If it can't run commands on your computer, it gives you the script to run yourself. A key you type into the chat also goes to the assistant's provider, and it opens the whole JSON API: [set it in your shell instead](configuration.md#uploading-local-photos-from-an-assistant) if you don't want that. Without `Api__Key` on the server, you are sent to the actor's page in the web UI.

In Claude Code, the prompt is `/mcp__javbuddy__upload_actor_photos`, if you named the server `javbuddy`. Not every app shows prompts: Copilot sessions in VS Code don't. [Uploading local photos from an assistant](configuration.md#uploading-local-photos-from-an-assistant) has the details and the script.

## All tools

**Access** says what a tool needs: *read* changes nothing in Javbuddy, *write* changes something and is on by default, and the others are only offered when you set the setting named there to `true` ([`Mcp__AllowDestructive` or `Mcp__AllowWatchHistory`](configuration.md#mcp-server)).

<!-- tools:start (made from the code, see "Contract snapshots" in CONTRIBUTING.md; don't edit by hand) -->

### Javbuddy itself

| Tool | What it does | Access |
|---|---|---|
| `get_system_status` | Javbuddy's version, start time, database migration state and each integration's health (javinizer-go, Prowlarr, qBittorrent, Jellyfin, ...). | read |
| `list_tasks` | The scheduled tasks (slug, name, interval, last and next run) and their most recent runs with status and progress. | read |
| `run_task` | Run a scheduled task now, as System > Tasks' Run now does (e.g. library-rescan, image-cache, movie-discovery-scan, r18dev-dump-import). | write |
| `get_disk_space` | Free and total space for the data directory, library roots, image cache and object store, by name (never the server path). | read |

### Library statistics

| Tool | What it does | Access |
|---|---|---|
| `get_library_statistics` | The library's figures for one area, as System > Statistics shows them: overview, storage, library, actors, scenes or (with Mcp__AllowWatchHistory=true) watched. | read |

### Finding movies and scenes

| Tool | What it does | Access |
|---|---|---|
| `search_library` | Search the library as the header search box does: movies by code or title, and actors by name, Japanese name or alias. | read |
| `check_codes` | The library status of up to 500 release codes at once: got, wanted, downloading, deleted (a movie that was removed from the library) or untracked. | read |
| `parse_release_title` | Find the release code in a release or file name (e.g. "\[Group] VLVO-135 1080p.mp4") and say whether the library has it, as check_codes would. | read |
| `lookup_movie` | A release's metadata by code (title, studio, release date, cast, cover) without adding it: from the r18.dev dump, else javinizer-go. | read |
| `list_movies` | The library's movies matching the filters, one page at a time (as the Movies page lists them). | read |
| `list_filter_options` | The studios, genres or video codecs of the library's movies, with how many movies have each, most used first, one page at a time. | read |
| `list_cleanup_queue` | The owned movies the Cleanup page would go through to decide what to delete, with their sizes, one page at a time. | read |
| `get_movie` | One movie with its metadata, tags, cast, versions (files) and flags, by movieId or by code. | read |
| `get_movie_nfo_status` | The movie's .nfo file checked against Javbuddy's metadata (nfoDrift: which side changed; and conflicts), with the .nfo Javbuddy would write. | read |
| `get_movie_clips` | A movie's scenes, highlights and apexes, with their time ranges, tags (own, inherited, rolled up), actors and media URLs. | read |
| `find_clips` | Clips of one kind (scene, highlight or apex) across the library, as the Scenes wall lists them, one page at a time. | read |

### Changing movies

| Tool | What it does | Access |
|---|---|---|
| `add_movie` | Add a movie to the library by release code and look up its metadata. | write |
| `set_movie_status` | Set a movie's status: got (owned) or wanted. | write |
| `set_movie_favorite` | Set whether a movie is a favorite. | write |
| `tag_movie` | Give a movie a tag, by tagId or by the exact name of an existing approved tag. | write |
| `untag_movie` | Take a tag off a movie. | write |
| `link_actor` | Add a tracked actor to a movie's cast. | write |
| `unlink_actor` | Take a tracked actor out of a movie's cast. | write |
| `update_movie_metadata` | Change some of a movie's metadata in Javbuddy. | write |
| `fetch_movie_metadata` | Scrape a movie with javinizer-go and compare it field by field with what Javbuddy has. | read |
| `apply_movie_metadata` | Apply chosen fields from a fetch_movie_metadata result to its movie. | write |
| `rescan_movie` | Rescan one movie now, as the web UI's Rescan does: its files and .nfo (read), javinizer-go metadata, actor links and Jellyfin link. | write |
| `bulk_update_movies` | Apply one edit to up to 200 movies: status, favorite, tags to add (existing approved tags only) and tags to remove. | write |
| `set_movie_version` | Edit one of a movie's versions (video files) in Javbuddy: make it the primary version, set its VR format, or its content type. | write |
| `review_movie` | One Cleanup review action on a movie: snooze, unsnooze, blacklist, unblacklist or reviewed. | write |

### Actors, tags, the r18.dev catalog and Discover

| Tool | What it does | Access |
|---|---|---|
| `list_actors` | The tracked actors by name, one page at a time (unidentified performers left out). | read |
| `get_actor` | One actor's profile, aliases, physical attributes and library counts, by actorId or by name (display name or alias; else a name search with a single hit). | read |
| `get_actor_missing_releases` | An actor's r18.dev releases the library neither tracks nor deleted, newest first, one page at a time. | read |
| `list_tags` | The library's tags (not actor tags, which list_actor_tags has) with how many movies and scenes carry each, and whether each is awaiting review, one page at a time. | read |
| `list_actor_tags` | The library's actor tags (tags on one actor within a movie or clip, like a hair colour) with how many movies carry each, one page at a time. | read |
| `list_tag_rules` | The rules for tags from metadata, one page at a time: ignored names, which metadata never adds as tags (ignore_tags makes these), and replacements, for which it adds another tag instead (merge_tags can make these). | read |
| `approve_tags` | Approve up to 500 tags at once, so they're no longer awaiting review. | write |
| `browse_catalog` | Browse the imported r18.dev catalog, newest first, each release with its library status as check_codes gives it (got, wanted, downloading, deleted or untracked), one page at a time. | read |
| `get_catalog_release` | Everything the imported r18.dev catalog has on one release, its library status as check_codes gives it, and the other releases of its series. | read |
| `list_discovery_candidates` | New releases found on studio sites, awaiting a decision (Movies > Discover), newest first, one page at a time. | read |
| `get_discovery_candidate` | Everything known about one discovered release, whatever its status (new, dismissed or added): its gallery, its actresses with their pages, when it was first seen. | read |
| `add_discovery_candidate` | Add a discovered release to the library and look up its metadata, as add_movie does. | write |
| `dismiss_discovery_candidate` | Dismiss a discovered release, so it leaves the Discover list and later scans don't bring it back. | write |

### Changing actors and tags

| Tool | What it does | Access |
|---|---|---|
| `add_actor` | Add an actor by name. | write |
| `update_actor` | Change some of an actor's profile in Javbuddy. | write |
| `set_actor_favorite` | Set whether an actor is a favorite. | write |
| `add_actor_alias` | Give an actor another name they're credited under. | write |
| `remove_actor_alias` | Take an alias off an actor, by the alias id get_actor lists. | write |
| `create_tag` | Add a tag, approved; with parentTagId, as a subtag of an approved top-level tag. | write |
| `update_tag` | Rename a tag or change its parent. | write |
| `remove_tag_rule` | Remove a tag rule, an ignored name or a replacement, by the kind and ruleId list_tag_rules lists. | write |

### Actor photos

| Tool | What it does | Access |
|---|---|---|
| `get_actor_photos` | An actor's photo gallery: all their albums, and one page of their photos, newest first. | read |
| `add_actor_photo` | Fetch an image from a URL (a JPEG, PNG or WebP, within the upload size limit) and add it to an actor's photo gallery, into one of their albums when albumId is given. | write |
| `set_actor_portrait` | Set an actor's portrait (profile picture) from an image URL (a JPEG, PNG or WebP) or from one of their gallery photos by photoId; give exactly one. | write |
| `create_actor_album` | Add an empty photo album to an actor's gallery. | write |
| `rename_actor_album` | Rename one of an actor's photo albums. | write |
| `move_actor_photo` | Move one of an actor's photos into one of their albums (send albumId), or take it out of its album and keep it in the gallery (send removeFromAlbum: true). | write |

### Releases and downloads

| Tool | What it does | Access |
|---|---|---|
| `search_releases` | Search Prowlarr for a tracked movie's releases (send movieId or code): the 50 with the most seeders, most first. | read |
| `get_download_queue` | The download queue (grabbed or taken-over downloads not yet sorted or removed), newest first, with qBittorrent's live progress, speed and ETA when it answers. | read |
| `get_queue_status` | How many downloads are in the queue, and how many are queued, downloading, seeding, completed (waiting to be sorted) and errored. | read |
| `get_download_history` | Downloads that left the queue (sorted or removed), newest grab first, one page at a time. | read |
| `get_deleted_movies` | Movies removed from the library, newest first, with the status each had. | read |
| `list_client_torrents` | Every torrent in qBittorrent, whoever added it, newest first, each with the download following it (if any, in the queue or already sorted) and the code its name suggests. | read |
| `take_over_torrent` | Take a finished qBittorrent torrent over for a movie, so it shows in the queue. | write |

### Grabbing, sorting and removing downloads

| Tool | What it does | Access |
|---|---|---|
| `grab_release` | Send a release from search_releases to qBittorrent: starts a real download. | needs `Mcp__AllowDestructive` |
| `look_up_download` | Have the movie of a finished download looked up, as Look up on the Queue page does, which it needs before it can be sorted. | needs `Mcp__AllowDestructive` |
| `sort_download` | Sort a finished download into the library: its files are moved there and get new names, metadata and an .nfo, as Quick sort on the Queue page does. | needs `Mcp__AllowDestructive` |
| `remove_download` | Take downloads out of the queue and their torrents out of qBittorrent. | needs `Mcp__AllowDestructive` |

### Deleting, merging and ignoring

| Tool | What it does | Access |
|---|---|---|
| `delete_movie` | Remove a movie from the library, as Delete on its page does without deleting files: its record, versions, tags and clips in Javbuddy go, and it's listed in get_deleted_movies. | needs `Mcp__AllowDestructive` |
| `delete_actor` | Delete an actor, as Delete on their page does: their links to movies, aliases and pictures go, and the movies keep the name in their cast, unmatched. | needs `Mcp__AllowDestructive` |
| `delete_tag` | Delete a tag, as Delete on the Tags page does: it comes off every movie and scene, and their genres are updated in Javbuddy. | needs `Mcp__AllowDestructive` |
| `ignore_tags` | Ignore up to 500 tags at once, as the Tags page's Ignore does: each is deleted, taken off every movie and scene, and no longer added by metadata naming it. | needs `Mcp__AllowDestructive` |
| `merge_actors` | Merge one actor into another, as the Merge dialog does, and delete the merged one. | needs `Mcp__AllowDestructive` |
| `merge_tags` | Merge up to 500 tags into one, as the Tags page's Merge does: their movies and scenes get the target instead, their subtags move to it, and they're deleted. | needs `Mcp__AllowDestructive` |

### Deleting actor photos

| Tool | What it does | Access |
|---|---|---|
| `delete_actor_photo` | Delete one of an actor's gallery photos, with the image Javbuddy stored for it. | needs `Mcp__AllowDestructive` |
| `delete_actor_album` | Delete one of an actor's photo albums as the gallery's Delete Album does: the photos in it are deleted with it, not moved out. | needs `Mcp__AllowDestructive` |
| `reset_actor_portrait` | Remove an actor's uploaded portrait, as the portrait dialog's Revert to Library Photo does, so the picture from their movies' library folders or their metadata shows again. | needs `Mcp__AllowDestructive` |

### Watch history

| Tool | What it does | Access |
|---|---|---|
| `get_watch_history` | What was watched in Javbuddy's own players: each play of a movie or clip, newest first, one page at a time. | needs `Mcp__AllowWatchHistory` |

<!-- tools:end -->
