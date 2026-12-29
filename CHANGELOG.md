# Changelog

All notable changes to this project are documented in this file, in [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) format. This project adheres to [Semantic Versioning](https://semver.org/); [Compatibility and versioning](docs/compatibility.md) lists what that protects. Before 1.0.0 a breaking change may land in a minor bump; from 1.0.0 on it takes a major one.

Conventions:

- Each release lists its changes under `### Added`, `### Changed`, `### Deprecated`, `### Removed`, `### Fixed` and `### Security`, in that order, leaving out an empty one.
- A change that needs something from you (editing a setting, a script, a bookmark or a reverse-proxy rule) is a bullet (normally under `### Changed`) that starts with **Breaking:**, or **Breaking (API)**, **Breaking (MCP)**, **Breaking (Docker)** and the like for one surface, and says exactly what to change. To find what to do when upgrading over several versions, search this file for "Breaking".
- Each bullet starts with a bold one-line summary and names its issue or pull request in parentheses, e.g. `(#255)`, when there is one.
- Each version heading links to its comparison on GitHub; the links are at the end of the file. A release's tag `vX.Y.Z` must equal `<Version>` in `Directory.Build.props`; the release workflow checks it before publishing the image.

## [Unreleased]

### Changed

- **The Prowlarr search shows placeholder rows while it runs.** The results table appears at once with shimmering rows that fade out downwards, instead of the line "Searching…". With reduced motion turned on, the rows stand still.

### Fixed

- **The configuration guide gives the right port for javinizer-go.** (#653) The example for `Javinizer__BaseUrl` said `http://javinizer:8080`; it is now `http://javinizer:8765`, as in the compose examples.
- **The troubleshooting commands in the guides work with the compose examples.** (#654) They used a container named `javbuddy`, which none of the examples creates, and failed with "No such container". They now go through `docker compose`, which finds the container by its service name.
- **The configuration guide names the right settings page for the library folders.** (#655) The entry for `LocalLibrary__RootPaths__0` sent you to **Settings > Connections**; the list is on **Settings > Metadata**.
- **The error page says what to do.** (#656) It showed developer advice about a "Development Mode". It now gives the request ID, says where the log is and links home, and it also appears when the database can't be read, where the browser could get an empty page before. The Not Found page has a link home too.
- **Page texts match what Javbuddy does.** (#656) **Library Import** describes group folders, and when a rescan marks a movie Got or Wanted. The **Settings** overview lists what each page holds, and **Activity > History** says where deleted movies are marked.
- **The message about a missing ffmpeg says how to fix it.** (#656) When a queued sort came to merging its VR parts and ffmpeg was no longer there, the error pointed to a settings section that has nothing about ffmpeg. It now names `Ffmpeg__Path`.
- **The docs cover a few things that were missing or wrong.** (#656) The README links to the troubleshooting sections, and the configuration guide says how to move from PostgreSQL back to SQLite. The local library format guide now says when writing metadata to an `.nfo` renames an actor entry that matches no name or alias: when the movie has one linked actor and the file one entry. The entry for 0.14.2 below notes that it has no GitHub release or `:0.14.2` Docker image.
- **The container log no longer grows without limit with the repository's `docker-compose.yml`.** (#657) It now keeps at most 3 log files of 10 MB. To get this in a compose file you already have, copy its `logging` block.
- **Different uncensored releases are no longer taken for the same movie.** Javbuddy ignored the last part of codes like `1pondo-010120_001` and `1pondo-010120_002`, the numbers after `heydouga-4017`, and the letter in `tokyo-hot-n1234`. With one of them in your library, adding another was refused as already there, and a torrent pack could record the wrong movie. Adding one could also give it the plays of another one you had deleted, and remove that one from the delete history. Codes like `010120-001-CARIB` matched every other date, and `010120-001` and `010120_001` (two studios) matched each other, as did `H4610-ORI1234` and `H0930-ORI1234`. The delete history is corrected at the first start, and no record is removed. Plays and pack entries already given to the wrong movie stay as they are. (#630)
- **A movie added or rescanned through javinizer-go gets its runtime.** (#631) It stayed empty, so the runtime filter left the movie out and sorting by runtime put it last. Movies you already have aren't filled in by themselves. If a movie's details came from javinizer-go, open it and choose **Refresh > Rescan**. If they came from its `.nfo`, or its folder has none, Rescan doesn't ask javinizer-go: choose **Refresh > Refresh with Javinizer** and tick **Runtime**. Rescan keeps a runtime that is already there, and adds none to a video you removed scenes from.
- **An actor whose name is another actor's alias can be opened and edited again.** Their page could open the other actor instead; it now opens the actor who has it as their name. A name that another actor has, also as an alias, is refused when you add, rename or import an actor, and the message says who has it; the API answers 409 and the MCP server refuses it too. Movies already linked to both stay so: merge the two if they are the same person, or remove the alias if they aren't. (#632)
- **Resuming the sort of a pack no longer moves movies you haven't checked.** If Javbuddy restarted or lost contact while javinizer-go was moving some movies of a pack, and javinizer-go finished in the meantime, the sort queue went on with the new lookup of the remaining movies. It then reported a failed sort, or could move those movies into the library too. Those movies are now left for you to check, or for **Sort when ready** if you turned it on, and the sort counts as done. (#633)
- **Deleting a movie now warns that Javbuddy's records of its downloads are deleted with it.** This was always so, but nothing said it: the downloads grabbed for the movie leave Activity > Queue or History, running ones included, and for a pack that covers its other movies too. The torrents stay in qBittorrent, but Javbuddy no longer tracks, sorts or deletes them, so a deletion you chose for after seeding no longer happens. The delete dialogs on a movie's page and in Cleanup now say how many there are and whether one is being sorted right now, and the descriptions of the API's and MCP's delete say it as well. (#634)

## [0.21.0] - 2026-12-28

**Updating from 0.20.x** needs no steps. Coming from 0.18.0 or earlier, read the [0.19.0 note](#0190---2026-12-25) first. The database is upgraded at the first start, after Javbuddy has written a pre-upgrade backup. Javbuddy then looks up the movies of finished downloads by itself; this moves nothing, and **Get finished downloads ready** under **Settings > Automatic sorting** turns it off.

### Added

- **Sorts run in a queue in the background.** Add several downloads and leave: they are merged and moved one after the other, also after a restart, and a sort that fails doesn't hold up the others. (#552)
- **A download can be deleted by itself after sorting.** Tick **Delete the download afterwards** before sorting, and the torrent and its files are removed from qBittorrent once the movie is in your library. It stays if its files could be the only copy, and also if a video that could be a second movie or a short last part was left out. (#552)
- **Torrent Sort has a file browser.** Open other folders than the download's own, filter, switch between list and grid, tick whole folders and let **Auto-select** pick every movie. A video without a code in its name can be given one. (#553)
- **Activity > Queue sorts downloads without opening each one.** Javbuddy checks a looked-up download: the match, the metadata, the folder it will get, its VR parts and the disk space. If all is well, **Quick sort** adds it to the sort queue, and **Sort selected** does so for several. Finished downloads can be looked up from the list too. (#554)
- **Torrent Sort handles packs of several movies.** Each movie has its own files, merge and questions. Sort the ready ones now with **Sort 2 of 3** and the rest later. For a movie Javbuddy doesn't have yet, choose **Add to Javbuddy** or **Leave out**, which **Put back** undoes; one button adds all of them. Once they are sorted, each one is listed with a link to its page. The download is only deleted once every movie you keep is sorted. If you leave out all the others, **Mark as sorted** finishes the download. (#556, #618)
- **Finished downloads can be sorted without you.** On the new **Settings > Automatic sorting** page, turn on **Sort them when every check passes**; a download that fails a check waits on the Queue page. It is off by default. By default it only sorts movies you don't have yet, and you can exclude indexers. Torrents you added to qBittorrent yourself are always left to you. (#555)
- **Torrents can keep seeding after sorting.** Under **Settings > Automatic sorting > Keep seeding**, pick an indexer from Prowlarr or enter a tracker's host, and give it a ratio, a number of days, or both. Its torrents stay as they are and your library gets a copy of the files, so they take up the space twice; merged VR videos are moved as before. **Activity > Queue** shows how far each torrent is, and one that is to be deleted after sorting waits until it has seeded long enough. (#557)
- **Deleting downloads after sorting can be made the default** on the same page, for every sort you or Javbuddy starts. It is off until you turn it on. (#555)
- **System → Status shows the database's version and size.** (#617) **Database** in the About section now names the version, e.g. "PostgreSQL 18.6" or "SQLite 3.50.4", and follows a PostgreSQL server that is upgraded while Javbuddy runs. **Database Size** is new.

### Changed

- **Torrent Sort is one page instead of seven steps.** It looks up the movie by itself when nothing about the files is unclear, which moves nothing, and shows the files, the match and the resulting folder together. Questions appear where they belong, with a count next to the sort button, and a movie of several files is listed once. (#553)
- **VR parts are merged after you have checked the movie, not before.** The merge runs in the queue, so you no longer wait for it before the lookup. The order and the merge name can be changed until then. (#553)
- **Activity > Queue is grouped by what has to happen next:** Sorting, Needs you, Ready to sort, Not ready yet and Sorted today. A download that can't be sorted yet says why, a question about one actor is answered in the list, and the sorts that wait can be reordered, taken out or set to delete their download. **Refresh** is now at the right end of the toolbar. **Remove selected** asks first and says what happens to the torrents and their files. (#554)
- **Javbuddy looks up the movie of a download as soon as it finishes**, so it is ready when you open the Queue page. Nothing is moved. To look them up yourself as before, turn off **Get finished downloads ready** under **Settings > Automatic sorting**. (#555)
- **The player opens a video a little faster when the library is on slow storage.** Before playing, it looked for the video file a second time to find its subtitles; it no longer does. This also applies when a playlist goes on to another movie and when you switch versions. (#620)

### Fixed

- **Movie links, badges and the dark theme's blue and red buttons are easier to read.** Their colours didn't stand out enough from the background. (#615)
- **A movie sorted shortly after another one is marked Got again.** If its folder is named more than just the code, Javbuddy looked for it in a folder list up to 30 seconds old, didn't find it, and left the movie as Wanted or Missing until the next library rescan. (#554)
- **Torrent Sort no longer picks an ad as the movie.** A small ad video in a folder named after the movie was shown as matched and selected along with it. Small videos without the movie's code in their name, and samples, are now left out, with the reason below the name; you can still select them. A video that could be either is marked "Check" and left for you to decide. (#551)
- **Two different movies in one folder are no longer offered as parts to merge.** Files with different codes in their names, such as `ABCD-041.mp4` and `ABCD-077.mp4`, count as separate movies. (#551)
- **Torrent Sort opens the files again for a sort that was undone in javinizer-go.** It showed "Looking up the movie…" without end. (#558)
- **Saving a movie in Torrent Sort's Review step no longer overwrites a change made in javinizer-go meanwhile.** (#486) This could happen when you also picked another source, poster or crop while the editor was open. The save is now refused with a message, and your edits stay in the editor. It also notices a source picked there for another part of the same movie.
- **Saving in Torrent Sort's Review step works after an actor conflict was decided.** (#606) If you then picked another source or fanart, or removed a screenshot, current javinizer-go versions could refuse the save because they had updated the cast themselves.
- **Saving in Torrent Sort's Review step works after taking the cast from another source.** (#606) Current javinizer-go versions could refuse that save because the cast had changed.
- **The first page opened after a normal PostgreSQL restart no longer fails with an error.** (#617) Javbuddy tried to use a connection the restart had closed, so after a restart or an upgrade of the server the first page failed until you reloaded it.
- **A pack you organized partly in javinizer-go shows what is left.** Javbuddy now lists the movies that are already sorted, and doesn't ask again about a video you skipped there because your library already had it. (#618)
- **Activity > Torrents no longer suggests a pack's number range as the movie code.** For "ABCD Pack 701-800" it suggested `701-800`, which added a movie that doesn't exist. It now takes the code of the pack's first video. (#618)
- **The player keeps the version you picked last.** If you picked another version while one was still loading, the first one could load later and replace it. (#620)

## [0.20.1] - 2026-12-28

**Updating from 0.20.0** needs no changes, and the database stays as it is. Coming from 0.18.0 or earlier, read the [0.19.0 note](#0190---2026-12-25) first.

### Added

- **Trickplay generation can be stopped.** (#601) Its entry in the sidebar has a cancel button. The first click finishes the current movie and drops the waiting ones; a second click, once the button has changed, stops the current one too. Movies left out this way don't count as failed: the next Trickplay Backfill, which runs once a day, queues them again.

### Changed

- **The sidebar shows every running task, not just one.** (#596) Scheduled tasks and work you started yourself (rescans, repairs, trickplay, imports) are now listed together, each with its own progress. Beyond three, **+N more** expands the rest. The collapsed sidebar shows how many there are, with their names in the tooltip. When work you started yourself fails, that is listed first for the few seconds it shows; until now it went unseen while other such work was running. Screen readers hear tasks start and end, no longer every progress update.
- **The Photos page shows only the photos.** (#603) The actor and album names no longer cover the photos in the grid. They are still shown when you open a photo full screen, where the album name is now a link that opens the album on the actor's page, with all its photos. The photos in the grid can now also be reached and opened with the keyboard.

### Fixed

- **Leaving the Scenes page no longer crashes the page you open.** (#595) Opening another page, such as Review, from the Highlights or Apexes view, or right after opening Scenes, could fail with an error until you reloaded. The wall also no longer switches to the Scenes view on the way out.
- **Leaving a page or closing a dialog while it is still opening no longer crashes the page.** (#598) This could happen on movie and actor pages, in Actor Photos, the video player, the clip and .nfo editors, the image viewer and the crop dialogs, and needed a reload. The player's Esc, N and P keys also keep working after it is quickly closed and opened again.
- **A filter clicked on another page, or a search in the header, opens its list at the top.** (#604) Clicking a studio or a cup size on the Statistics page, for example, went to wherever you had last scrolled on the Movies or Actors page. Going back to either page still returns to where you left it.
- **More unsaved changes survive a long disconnect.** (#590) Edit Metadata on a movie's page, the metadata editor of the sort wizard, Add a movie and Add an actor come back with what you had entered. When a movie's field you edited was changed elsewhere meanwhile, saving still asks before replacing it; the sort wizard refuses to save over a result that was.
- **A page that comes back after a long disconnect with the video player open can be clicked again.** (#590) Parts of it stayed blocked until you reloaded.

## [0.20.0] - 2026-12-27

**Updating from 0.19.x** needs no steps. Coming from 0.18.0 or earlier, read the [0.19.0 note](#0190---2026-12-25) first. The database is upgraded at the first start, after Javbuddy has written a pre-upgrade backup.

### Added

- **Statistics shows what removing scenes has saved.** (#559) The Storage tab has the disk space, movies, scenes and length, the average per movie, how much larger the library would be otherwise, the movies that saved the most, and the space freed per month. Only movies that are still trimmed count: one that was deleted, lost its file or was replaced by a full-length file saves nothing. Counting starts with this version; scenes removed earlier weren't recorded.
- **Statistics shows how the library grew and what is in it.** (#561) Overview has the library's size or number of movies over time (up to ten years back), and how many movies have scenes, highlights, apexes or none of them. Library has the top studios, labels, series and directors, the movies per release year with the oldest and newest one, how much space extra versions take, and how many movies have subtitles. A studio, label, series, director or release year opens the Movies page with its movies. Growth goes by the date each file was added, so files deleted or replaced since then are missing from the earlier totals.
- **Statistics shows what takes the space and what was grabbed.** (#562) The Storage tab has the biggest movies and those with the most GB per hour, the average file size and bitrate by resolution or video codec, the size of the torrents grabbed in each of the last 12 months, and the grabs per indexer. Grabs come from the download history, which loses a movie's entries when the movie is deleted. Torrents added outside Javbuddy, and grabs that never showed up in qBittorrent, don't count.
- **Statistics shows how much space deleting movies has freed.** (#563) The Storage tab has the total, the space freed per month next to what removing scenes saved, and the largest movies you deleted. Only movies deleted together with their files count, until you download them again. Hard-linked files count in full, even while a torrent client still keeps the data. Clearing the history of deleted movies changes nothing here. Counting starts with this version; movies deleted earlier weren't recorded.
- **Statistics shows more about your actors, with their photos.** (#564) The Actors tab ranks the top actors by movies, runtime, size, apexes or highlights, the first three with large photos. It also has the actors' age when their movies came out, their heights and cup sizes where those are known, and how many of them have one movie, two to four, or five and more. Runtime and size cover the movies with a file, and a movie counts in full for each of its actors.
- **Statistics shows more about scenes, apexes and tags.** (#565) The Scenes tab has the average length of a scene and a highlight, the scenes per movie and apexes per hour (over the movies that have any), where in a movie apexes fall, and the movies with the most apexes, in total or per hour. Top tags can also be those on scenes or highlights, counting the tags passed down to them and those of the clips inside them. A subtag doesn't count for its parent, though the filters include it. A new list has the tags that most often appear on the same movie.
- **Statistics opens the movies and actors it counts.** (#567) Clicking a resolution, video codec, library root, age, kind of scene coverage or "Subtitle file" opens the Movies page with those movies, and a height or cup size opens the Actors page with those actors. The Movies page can now filter by label, series and director too, in its Filter menu.
- **Statistics shows what you watched.** (#566) A new Watched tab has the hours watched, in total and per month, the movies played most or longest, the scenes, highlights and apexes played most, the actors watched most, and how many movies you never watched, which opens them on the Movies page. Clicking a month shows what was watched in it, by movie, by clip or day by day. Javbuddy now records how long movies and their clips run in its own players, also while you edit scenes, but not in Review, DeoVR or Jellyfin. Pauses and skipped parts don't count. A play is 5 minutes without closing the player, or half of a movie shorter than 10 minutes. A clip is played once half of it ran; its time counts towards the movie, but it is never a play of the movie, so a movie you only watched clips of stays "Never watched". The plays of a clip you deleted still count in the totals. A clip counts for the actors in it, a whole movie for its whole cast. A deleted movie stays in the history with its code and title, and still counts for its actors; added again, it gets its history back. (#585) Deleting a movie or clip also saves its tags, and a movie's studio, label, series, director, release year and whether it is VR, with its history. Merging actors or tags, or replacing a tag by a rule, carries over to the history; deleting one removes it from there too. Recording is on by default; **Settings > UI > Watch history** (or `WatchHistory__Enabled`) turns it off, which hides all of this and keeps what was recorded until you clear it with the button there. Counting starts with this version.
- **Movies and clips can be filtered and sorted by what you watched.** (#566) The Filter menu on the Movies and Scenes pages, and that of a DeoVR group, has a Watched section: never watched, number of plays, time watched and when it was last watched. All three are new sort orders too. On the Scenes page they go by the clip's own plays. A movie's page has a badge with how often and how long you watched it, and when last in its tooltip, and the cards on the Scenes page and an actor's page show how often a clip was played.

### Changed

- **Statistics has tabs.** (#560) Overview, Library, Storage, Actors and Scenes each load when you first open them, and the address remembers which one is open. The tab you leave stays in view until the next one has its numbers, so switching doesn't flicker. Movies added and space freed per month are now column charts that also show the months with nothing. A replaced file or an extra version no longer counts as an added movie. Top actors, top tags and the biggest savings link to the actor, the movies with that tag and the movie. The library roots are compared by size instead of by number of movies.
- **Long filter selections are remembered.** (#567) A page with many studios, genres or other names picked in its filters no longer comes back with an older selection. The Movies page forgets the names when there are too many for the browser to store.
- **Statistics groups resolutions by width.** (#567) Before, it went by height, so a 7680×3840 VR movie counted as 4K while the Movies page's filter lists it under 8K.
- **Play is always the last badge on a movie's page.** (#566) Before, "Open in Jellyfin" came after it.

### Fixed

- **Pages no longer flicker when you open them.** (#576) Actors, Missing, Activity > History and Movies > Tags showed their list, blanked to grey placeholders and showed it again, which was most visible on PostgreSQL. System > Status no longer jumps down when the sub-service checks come in.
- **Actor and movie pages are up to date after a long disconnect.** (#578) When the connection was gone for more than about 30 seconds, for example while a laptop slept, the page came back with the data from when it was opened. This also applies to an actor's Edit and Missing pages.
- **The Movies page is up to date after a long disconnect.** (#580) It came back with the movies and counts from before the connection was lost. Filters, sort order and position are kept, as before. Activity > Queue and some Settings and System pages could also show old data, if you had clicked the link of the page you were already on.
- **Movies > Tags no longer flickers with a very long tag list.** (#582) The first rows and the counts stay in view while the rest loads. Searching, sorting or selecting all before that waits for the whole list.
- **System > Status no longer jumps when the disk space comes in.** (#582) Each location has its row from the start.
- **The Movies page keeps a search typed over the one in its address.** (#582) After a long disconnect, a page opened from a link with a search showed that search again.
- **Unsaved changes survive a long disconnect.** (#582) An actor's Edit page, Settings > Connections, Metadata and DeoVR, and System > Backups come back with what you had changed, and the drawer or group you had open. Fields you didn't touch show what is saved now. An API key you had typed isn't kept: the field asks you to type it again.
- **A damaged filter cookie no longer breaks a page.** (#578) Movies, Actors, Missing and other pages that remember their filters showed an error until the cookie was cleared. They now open with the default filters.

## [0.19.3] - 2026-12-26

**Updating from 0.19.2** needs no changes, and the database stays as it is. Coming from 0.18.0 or earlier, read the [0.19.0 note](#0190---2026-12-25) first.

### Added

- **Torrent Sort settles actor conflicts instead of failing at the last step.** javinizer-go refuses to organize a movie whose scraped cast differs from its own actor list, with the error "apply blocked by an open credit collision". Javbuddy now decides from your actors: a name that is an alias of the same actor is added as an alias in javinizer-go, a name only Javbuddy knows replaces the one javinizer-go has, and a different photo no longer matters. If your actors don't settle it, the Review step asks who it is before you continue.

### Fixed

- **Retry works after javinizer-go failed to organize a file.** It skipped every file that had failed before, so the same error came back even after you had fixed the cause.
- **A movie plays right away after its scenes were removed or its video was repaired.** If you had already played it since opening the page, the browser kept using the old video from its memory, and the movie only played properly after a page reload. This also applies to writing scene chapters.

## [0.19.2] - 2026-12-26

**Updating from 0.19.1** needs no changes, and the database stays as it is. Coming from 0.18.0 or earlier, read the [0.19.0 note](#0190---2026-12-25) first.

### Changed

- **Import actors names its source as text.** The **Source** dropdown had a single entry, Local Library, so it is now shown as plain text. Scanning and importing work as before.

### Fixed

- **A failed save in a dialog or editor shows the error instead of breaking the page.** Adding an alias, merging or creating tags, merging actors, setting a tag's parent, editing a movie's cast or actor tags, adding photos, images or stills, deleting a movie, starting a scene removal or an .nfo write, editing metadata in the sorting wizard, and the search boxes (the one in the header too) now say what went wrong, for example while the database is busy with maintenance, so you can try again without reloading. The same goes for dialogs that can't load what they show when they open: merging, creating and parenting tags, merging actors, deleting a movie, writing .nfo files, and the sorting wizard's metadata editor. When a change was saved but the page couldn't be refreshed afterwards, the message says that, so you don't make the change twice. A movie delete that included its files and then failed says that the files may already be gone, and lists what is left.
- **Sorting the Missing page no longer breaks it when the list can't be loaded.** The movies already shown stay in the order they had, with the reason above them, and clicking Release Date again retries the order you asked for.
- **With `ImageCache:Mode` set to `Thumbnails`, an old full-size file that can't be deleted no longer breaks images.** The new thumbnail was already saved, but the image still failed to load the first time, and the Image Cache task counted it as failed. The leftover file is now skipped, and the Image Cache task removes it once it can be deleted.
- **Importing an actor from minnano-av.com finds the one you already have when their Japanese name has full-width capital letters.** With SQLite, a name such as "ＲＩＯ" never matched, not even itself, so the import could add the same actor a second time under another reading of the name.
- **Settings saved for the first time from two places at once are no longer lost.** When two tabs, or a tab and a background task, first saved the same settings at the same moment, one of the two was silently ignored. Now both are applied, one after the other.
- **Changing a movie's status through the API or an MCP assistant, one at a time or in a bulk edit, now makes Jellyfin Link Sync look for it at its next run.** In the app, the button on Movie Detail already did that. A movie set to Got through the API or MCP could wait up to 7 days for its **Open in Jellyfin** link if an earlier lookup had found nothing.

## [0.19.1] - 2026-12-25

**Updating from 0.19.0** needs no changes, and the database stays as it is. Coming from 0.18.0 or earlier, read the [0.19.0 note](#0190---2026-12-25) first. If you removed scenes from a movie on 0.19.0, its runtime is still the old one; see below for how to correct it.

### Fixed

- **A preview that finishes generating while you hover its apex, scene or highlight now starts playing (#536).** Only its still picture appeared until you moved the pointer away and back.
- **The last movies of a filtered list no longer go missing behind an empty placeholder row.** When a list was slightly longer than the first 60 entries, such as 61 movies in seven columns, the rest never loaded and an empty card stood below the last row. The same fix applies to the other card grids.
- **Removing scenes no longer sits at 100% while it's still cutting.** The percentage was measured against the shortened video, but the whole original has to be read, so it reached 100% too early. It now follows the whole file, then says that the new file is being finished and checked.
- **Removing scenes updates the movie's runtime, in Javbuddy and in its `.nfo`.** Both kept the runtime from before the cut. For a movie you already cut, correct `<runtime>` with **Tools > Edit .nfo**, run **Library Rescan** under **System > Tasks**, then click the movie's NFO badge and choose **Import from .nfo**. That takes over everything in the file, not only the runtime, so write other changes you made in Javbuddy to the `.nfo` first.
- **The `.nfo` editor says how to take over your edits.** After saving, it pointed to a **Refresh > Local** that no longer exists.

## [0.19.0] - 2026-12-25

**Updating from 0.18.0** needs no steps. Coming from 0.17.1 or earlier, read the [0.18.0 list](#0180---2026-12-24) first. The database is upgraded at the first start, after Javbuddy has written a pre-upgrade backup.

### Added

- **Remove whole scenes from a movie's video to save disk space.** Movie Detail > **Tools > Remove scenes…** shows the movie on a timeline with trickplay previews. Pick the scenes to drop, or the footage outside them, or let **Keep only** select every scene without a certain actor, tag, favorite or highlight for you; then see roughly how much space that frees, and confirm. The video isn't re-encoded, so nothing loses quality and a few seconds can remain at each cut. Scenes, highlights, apexes, the file's chapters and text subtitles next to it move along. **This can't be undone:** the original file is deleted once the shortened one has been checked. Movies with several versions aren't supported yet.

### Fixed

- **The VR 2D button only appears for VR videos (#530).** The players offered it for every video, including flat and 3D ones. It follows the format of the version you're playing, so if it's missing on a VR video, set the format on Movie Detail.
- **Repairing a video no longer looks stuck near 100%.** Once everything is copied, the dialog says that it is finishing and checking the new file, which can take minutes on a large one.

## [0.18.0] - 2026-12-24

**Updating from 0.17.x** takes one step for everyone who uses javinizer-go, and more if scripts, assistants or dashboards talk to Javbuddy. Coming from 0.16.1 or earlier, read the [0.17.0 list](#0170---2026-12-23) as well. The database is upgraded at the first start, after Javbuddy has written a pre-upgrade backup.

1. **Update javinizer-go to 1.7.0 or later first.** Javbuddy now needs it.
2. **Do you use the API?** Unknown fields in request bodies and uploads, filter ids that name nothing and differently spelled fixed values are now refused, and some sort values and response fields have new names.
3. **Do you use MCP?** The same names changed, and an unknown filter id is an error.
4. **Do you have dashboards or alerts on Javbuddy's metrics?** The `outcome` and `task` label values changed.
5. **Did you copy the Kubernetes example?** Add `strategy: { type: Recreate }` to your Deployment.

Each is a bullet below, under **Breaking** or, for Kubernetes, under Fixed.

### Added

- **Javbuddy sets up javinizer-go's sorting layout and folder access for you (#226).** New setups no longer need to edit javinizer-go's `config.yaml`. After a successful connection test, **Set up sorting layout** creates a javinizer-go profile named `javbuddy` with the folder and file names Javbuddy can read, and Torrent sort uses it while it exists. When a planned sort doesn't fit, **Fix this** in the Preview step corrects it without scraping again. When javinizer-go isn't allowed to open a download, the Scan step offers to allow the folder.
- **Discover can scan SOD Create and Deeps.** Like the other studios, each is off until you enable it in Settings > Metadata > Studio sources, where SOD Create is called SOD. SOD Create's site gives only the month for most VR titles, so those say "Date to be announced", and it has no gallery images.

### Changed

- **Breaking: javinizer-go 1.7.0 or later is needed (#226).** It was 1.1.0. The sorting layout uses profiles, which 1.7.0 added. Update javinizer-go before Javbuddy. If you already changed javinizer-go's own settings to fit Javbuddy, they keep working and there is nothing else to do.
- **Breaking (API): a request body with a field the route doesn't know is refused.** Every `/api/v1` route that takes a JSON body now answers 400 and names the field, also inside a nested object (`filter.studio`), and changes nothing. Until now most routes ignored such a field, so a misspelled filter sent to `POST /nfo/push` selected every movie with changes to write. **What to change:** remove or correct any field in your scripts' request bodies that the [reference](docs/configuration.md#public-api) at `/api/docs` doesn't list, including extra ones you send for your own use. Upper and lower case in field names still don't matter, unknown query-string parameters are still ignored, and so are unknown arguments to MCP tools.
- **Breaking (API): an upload with a form field the route doesn't know is refused.** The two multipart uploads, `POST /actors/{id}/photos` and `PUT /actors/{id}/portrait`, now answer 400, name every such field, and store nothing. Until now they ignored it, so photos sent with a misspelled `albumId` landed outside the album. A file sent as `albumId`, or text sent where the file belongs (`files=a.jpg` instead of `files=@a.jpg` in curl), is refused in the same way. **What to change:** send no text field but `albumId` with photos, and none with a portrait. The files themselves can still have any other field name, and upper and lower case still don't matter.
- **Breaking (API): a fixed value in a request body must be spelled exactly.** `sort` in `POST /movies/query`, `contentType` in `PATCH /movies/{id}/metadata` and `PATCH /movies/{id}/files/{fileId}`, `vrType` in the latter, and `cupSize` in `PATCH /actors/{id}` also took another casing (`Title`, `Censored`, `vr180 sbs`, `e`) or spaces around the value. They now answer 400 and say what is accepted, as every other field with fixed values already did. Query-string parameters and MCP tools still take any casing.
- **Breaking (API and MCP): a filter naming an id that doesn't exist is an error, not an empty list.** An unknown `tagId` already was; now an unknown `actorId` on `/movies` and `/clips`, an unknown `movieId` on `/clips`, and an unknown id in `actorIds`, `excludedActorIds`, `actorTagIds` or `excludedActorTagIds` of the `filter` on `/movies/query` and `/nfo/push` are too: a 400 naming each one. A tag that isn't an actor tag counts as unknown in the two actor tag lists. The MCP tools `list_movies` and `find_clips` do the same. A script that keeps ids, for an actor since deleted or merged, say, should drop or look them up again.
- **Breaking (API): the tag sorts and four response fields have new names.** Fixed values are now camelCase everywhere, as the documentation says, and the same thing has the same name in every answer. The old names are gone, so change them in scripts:

  | Where | Old | New |
  | --- | --- | --- |
  | `sort` of `GET /tags` | `most-used` | `mostUsed` |
  | `sort` of `GET /tags` | `least-used` | `leastUsed` |
  | `GET /movies/{id}/nfo` and `POST /movies/{id}/nfo/check` | `direction` | `nfoDrift` |
  | `POST /movies/{id}/nfo/sync` | `drift` | `nfoDrift` |
  | Items of `GET /queue` and `GET /history`, and the answer of `POST /torrents/{hash}/takeover` | `errorMessage` | `error` |
  | `genreItems` of `GET /movies/options` and of every answer that is a whole movie, such as `GET /movies/{id}` | `parent` | `parentName` |

  An old sort is refused with a 400 that lists the new ones. No request body field was renamed, so requests that send one stay as they are.
- **Breaking (MCP): the same names changed in the MCP tools.** Assistants read the new names from the tool list; change them in saved prompts and in clients that read the results:

  | Tool | Old | New |
  | --- | --- | --- |
  | `sort` of `list_tags` | `most-used` | `mostUsed` |
  | `sort` of `list_tags` | `least-used` | `leastUsed` |
  | `get_movie_nfo_status` | `direction` | `nfoDrift` |
  | `get_download_queue`, `get_download_history`, `take_over_torrent` | `errorMessage` | `error` |
  | `genreItems` of `get_movie` | `parent` | `parentName` |
- **Breaking (metrics): every Javbuddy metric uses the same `outcome` words, and `task` is the task's fixed slug (#509).** An `outcome` is now always `succeeded`, `failed` or `cancelled`, and a task run can also be `interrupted`. The `task` label no longer changes when a task's display name does. **What to change:** the label values below in your dashboards, alerts and recording rules; the metrics' names are the same as before.

  | Series | Label | Before | Now |
  |---|---|---|---|
  | `javbuddy_scheduled_task_runs_total` | `outcome` | `success` | `succeeded` |
  | | | `failure` | `failed`, `cancelled` (stopped from System → Tasks) or `interrupted` (cut off by Javbuddy stopping) |
  | `javbuddy_torrent_grabs_total` | `outcome` | `success` | `succeeded` |
  | | | `failure` | `failed` |
  | `javbuddy_vr_merge_jobs_total` | `outcome` | `success` | `succeeded` |
  | | | `failure`, `error` | `failed` |
  | `javbuddy_ffmpeg_runs_total` | `outcome` | `success` | `succeeded` |
  | `javbuddy_scheduled_task_runs_total`, `javbuddy_scheduled_task_duration_seconds`, `javbuddy_scheduled_task_last_success_timestamp_seconds` | `task` | `Database Backup` | `database-backup` |
  | | | `Database Maintenance` | `database-maintenance` |
  | | | `Image Cache` | `image-cache` |
  | | | `Jellyfin Link Sync` | `jellyfin-link-sync` |
  | | | `Library Maintenance` | `library-maintenance` |
  | | | `Library Rescan` | `library-rescan` |
  | | | `Movie Discovery Scan` | `movie-discovery-scan` |
  | | | `qBittorrent Sync` | `qbittorrent-sync` |
  | | | `r18.dev Dump Import` | `r18dev-dump-import` |
  | | | `Trickplay Backfill` | `trickplay-backfill` |

  To keep counting every task run that didn't succeed, as `failure` did, use `outcome=~"failed|cancelled|interrupted"` inside a `sum by (task)`. What Prometheus stored before the update keeps the old values.
- **Every task's run counts are there from the start, and runs cut off by a crash are counted.** `javbuddy_scheduled_task_runs_total` shows all four outcomes of every task at 0, so `increase()` also sees a task's first failure after a restart. A run left unfinished by a crash, which wasn't counted before, is counted as `interrupted` at the next start. See [Task run outcomes](docs/configuration.md#task-run-outcomes). (#509)
- **The OpenAPI document says which request values are needed and which may be null.** `/api/v1/openapi.json` showed the body of most write routes as optional, required fields as possibly null, and query parameters such as `q` for `/search` as optional, although leaving one out or sending null has always been a 400. They are now marked as required or not nullable, as are the fields a `PATCH` can't clear and the `status` and `errors` of an error answer. The routes accept the same requests as before. If you generate a client from the document, generate it again and expect stricter types.
- **The OpenAPI document shows the numbers in answers as plain numbers.** `/api/v1/openapi.json` listed each one as a number or a string, although the API only ever sends numbers. A client generated from the document now gets a number type for them, so generating it again can change types your code uses. Request bodies keep both forms, except the numbers of a `PATCH` (`heightCm`, `bustCm`, `waistCm`, `hipsCm`, `parentTagId` and a photo's `albumId`), where a string has always been a 400. Nothing the API sends or accepts changes.
- **The OpenAPI document gives Javbuddy's version.** `info.version` in `/api/v1/openapi.json` was always `1.0.0`; it is now the version `GET /system/status` reports.
- **The documentation names the supported versions of each integration.** [Supported versions](docs/configuration.md#supported-versions) lists the minimum, where there is one, and the tested versions of javinizer-go, Prowlarr, qBittorrent, Jellyfin, FlareSolverr and Trawl.
- **Breaking (API and MCP): the r18.dev catalog says `downloading` for a wanted movie with an active torrent.** `GET /catalog/releases`, `/catalog/releases/{code}`, `/catalog/releases/{code}/related` and `/catalog/suggest`, and the MCP tools `browse_catalog` and `get_catalog_release`, said `wanted` for a movie that `/movies/status` and `check_codes` called `downloading`. All of them now give the same status. The `status=wanted` filter still lists every movie you track but don't own yet, so its results can say `wanted` or `downloading`. **What to change:** where a script checks a catalog release for `wanted` to find what you don't own yet, accept `downloading` too. The `status` of `/movies` and the other movie routes is still only `wanted` or `got`; [Compatibility](docs/compatibility.md#the-json-api-apiv1) lists the values per route.
- **A Discover scan recognizes a movie you already track under another form of its code**, such as `DSVR-2035` for a release the studio lists as `3DSVR-2035`, and no longer offers it. Before, only adding it noticed.
- **Actor portraits load without searching the library.** A portrait that is already cached is served as it is, instead of looking through the `.actors` folders of the actor's movies for a newer one on every request. That search now runs when an actor has no cached portrait yet, and once a day in the Image Cache task, so a portrait you replace in a movie's `.actors` folder shows up after the task's next run (or run it from System → Tasks). Portraits you upload, crop or delete in Javbuddy still change at once.
- **The browser keeps actor portraits instead of asking for them again on every page.** Where a page knows which version of a portrait it shows (the Actors grid, an actor's page, a movie's cast), the browser no longer checks with Javbuddy each time; a changed portrait still appears at once. A movie poster that comes straight from the remote cover is kept for five minutes, like the other posters.
- **Posters of Wanted movies and the Image Cache task do less work on large libraries.** A movie without a folder used to be compared with every folder in the library on each poster request, and the Image Cache task also listed the library folders again every 30 seconds while it ran. Both now look the movie up directly, and the task lists the folders once per run.
- **Library Rescan reads the MediaInfo setting only for movies it has to probe again**, not once for every movie.
- **Renaming, merging, deleting or ignoring a tag that many movies have uses far less memory.** Updating the movies' genre text loaded every affected movie in full, together with all of its tags. Now only the genre text is read, and only the movies whose text really changes are written.
- **Importing or enriching many actors at once uses far less memory.** Re-matching every movie's cast, which happens when more than 25 actors change together, held every cast link of the library in memory; it now goes through the movies 500 at a time. Refreshing an actor's metadata no longer loads all of the actor's movies either, only their codes.
- **Actors without a portrait no longer cause a library search every time they are listed.** The search box, the cast search and the merge dialog looked through the `.actors` folders of all the actor's movies on each request. Javbuddy now remembers for five minutes that there is none, so an image you put into an `.actors` folder yourself can take that long to appear. An upload, a download, a new name or a new movie still counts at once.
- **Scanning for and importing actors is faster on large libraries.** Each name found is looked up among your actors instead of being compared with every one of them.
- **A movie's extra images load with half the folder reads.** The `extrafanart` folder was listed twice for every image.

### Fixed

- **A queue removal that only partly works says what happened.** When qBittorrent doesn't remove some torrents, `POST /api/v1/queue/remove` and `DELETE /api/v1/queue/{id}` answer 502 as before, but the answer now lists the downloads that were removed (`removed`) and the ones still in the queue (`failed`, each with its `id` and `error`), and the API's OpenAPI document declares it. The MCP `remove_download` tool's error names them too. When qBittorrent can't be reached, a removal of many downloads now stops at the first one instead of waiting for each, and a removal that is interrupted no longer leaves downloads in the queue whose torrents are already gone.
- **An interrupted upgrade no longer keeps Javbuddy from starting (SQLite).** If Javbuddy was killed while it upgraded the database, every later start waited forever, with nothing in the log. It now notices the leftover lock, says so in the log and continues the upgrade. If another Javbuddy is still upgrading the same database, it waits for it and logs that. An upgrade that was interrupted at a point it can't continue from now says to restore the pre-upgrade backup. See [Upgrading](docs/getting-started.md#upgrading).
- **An upgrade that keeps failing no longer fills the disk with backups.** Each restart used to write another full pre-upgrade backup, and those are never deleted automatically. Javbuddy now keeps the one it already made, as long as the database hasn't changed since, and removes the unfinished backup of a start that was killed.
- **Deleting actor photos and albums asks first.** **Delete album and photos** removed the album and every file in it with one click, and **Delete** in the photo viewer, on an actor's page and on Actor Photos, didn't ask either.
- **The Prowlarr search dialog no longer shows another movie's releases.** If you closed a slow search and opened one for another movie, the first movie's releases could replace the list, and **Grab** then filed that torrent under the second movie. A search you have left is now cancelled and its results are dropped, and a grab that fails after you have left it names its movie.
- **A backup of a database over 4 GB can be restored.** Javbuddy made and listed such backups, but **Restore** on System → Backups refused them. The 4 GB limit now applies only to **Import**, which says what to do with a larger backup: copy it into the backup folder on the server. See [Restoring a backup over 4 GB on another server](docs/getting-started.md#restoring-a-backup-over-4-gb-on-another-server).
- **A restore that doesn't fit on the disk is refused up front.** Javbuddy now checks the free space before it unpacks a backup, and again before it applies the restore at the next start, and says how much is needed where. Before, the disk ran full partway, and each start that failed could leave another pre-restore backup behind.
- **The Kubernetes example no longer runs two versions at once during an update.** With Kubernetes' default rolling update, the new version migrated the database while the old one was still writing to it. If you copied the example, add `strategy: { type: Recreate }` to your Deployment and keep `replicas: 1`: only one Javbuddy may run against a database, on SQLite and PostgreSQL alike. See [Configuration](docs/configuration.md#kubernetes-example).
- **The documentation now describes the library folder layout as the scan reads it.** The library guide said that every folder directly in a root is one movie, but movies can also sit in one or two group folders, such as one per studio. It didn't say that a group folder with a video of its own, or with a name like a code, can be taken for a movie and hide the ones inside. [Folder layout](docs/local-library-format.md#folder-layout) now lists these rules, how folder names are matched to codes, which of two folders is used, and what isn't guaranteed. How the scan works hasn't changed.
- **Importing or refreshing an actor no longer adds an alias that is another actor's name.** The minnano-av import, **Refresh** on an actor's page and the metadata batches could add one, and that actor's movies were then linked to both. Such an alias is now skipped, as when you add it by hand, and the rest is still imported. The check now also ignores spaces, as matching movies to actors does, so `通野 未帆` is recognised as the name of `通野未帆`, when adding an alias by hand too. The import dialog names what it skipped, and `POST /actors/{id}/refresh` lists it in the new `skippedAliases` field; everywhere else it's in the log. Aliases already stored stay: if a movie shows an actor who isn't in it, look for the other performer's name under **Aliases** on that actor's Edit page and remove it.
- **Closing an image viewer or the video player leaves the page where it was (#493).** In browsers whose scrollbar takes up space, opening one made the page behind it slightly wider, so the cards moved and, far down a long page such as Discover, you came back to a different place. The page behind now stays as it was.
- **Torrent sort no longer offers to delete a download that is your library's own copy.** For a torrent that downloads straight into a library folder, the check before deleting compared the movie's file with itself, so deleting the torrent's files could delete the movie. Deleting is now refused, with the reason, when the torrent's files are inside a library folder. Javbuddy also asks qBittorrent what is in the torrent's folders, so it recognizes the movie's folder when qBittorrent sees it under another path. Downloads that were moved, copied or hard-linked into the library can be deleted as before.
- **A download that javinizer-go sorted no longer stays "not sorted" for good.** One failed status check while the files were being moved, or a restart of Javbuddy, was enough: the movie stayed Wanted, and Retry failed because javinizer-go doesn't organize a finished job twice. Torrent sort now puts up with a few failed checks, and Retry picks up a job that is still running or already finished. Javbuddy also checks the downloads in the queue about once a minute and marks those that were organized without it noticing, including ones stuck from before this update. A job whose files were moved back in javinizer-go doesn't count as sorted.
- **A drive that isn't mounted no longer sets its movies back to Wanted when its empty mount folder is still there.** Library Rescan and a movie's own Rescan took the empty folder for a library whose movies were all deleted. The first rescan after the drive returned then replaced edits not yet written to the `.nfo`. A library folder that is empty although Javbuddy has movies in it now counts as offline, like a missing one: its movies stay as they are, and **Library Import** and the movie's page say why. The same goes for a folder inside a library folder, such as a drive mounted at `/media/vr` when `/media` is the library folder; its movies also keep their cached images. Javbuddy notes which folder a movie is in at the next rescan that finds it. If you did empty such a folder yourself, use **Mark as Wanted** on its movies ([how](docs/library-guide.md#importing-an-existing-collection)).
- **Actor Photos no longer jumps to other photos in two rare cases (#489).** With the browser zoomed or the display scaled, scrolling could move the photos by one row. And when the connection dropped while the window was being resized, the page came back at a different place in the collection.
- **Merging VR parts no longer accepts a file with missing video.** With an incomplete or damaged part, ffmpeg can report success although part of the video is missing, and Javbuddy only checked the number of chapters. It now also checks that the merged file is as long as its parts together and holds each of them to its end. If not, it removes the merged file, leaves the parts as they are and names the part to look at. A part whose length can't be read is refused before merging.
- **A broken `.nfo` no longer blanks a movie.** When a rescan marked a Wanted movie as Got and its `.nfo` was damaged, empty, still being written or not readable for Javbuddy, the movie lost its title, description, studio, cast and tags. It now becomes Got and keeps them. Library Rescan names such movies in its result, and a movie's own **Refresh → Rescan** and **Add a movie** say what is wrong with the file. A movie that has no metadata yet takes the `.nfo` at the first rescan that can read it; for the others, the differences then show up as an `.nfo` conflict to review. The Rescan that marks a movie as Got doesn't replace the kept metadata from javinizer-go either. In the API, `POST /movies/{id}/rescan` has a new field `nfoUnreadable`, and `POST /movies/{id}/nfo/sync` answers with `written: false` for a broken file instead of failing.
- **After merging VR parts, Torrent sort lets you delete the torrent's files (#512).** The parts never have the same size as the merged video in the library, so deleting them was refused with no way past it. When sizes don't match, Javbuddy now shows a warning with the files and what your library folder holds, and deletes them once you confirm it. If a merged video that may not be sorted yet is still in the torrent's folder, the warning names it; qBittorrent leaves that file there. Javbuddy still refuses while the library has no video file of its own for the movie, or when the files are the library's own.

## [0.17.1] - 2026-12-23

**Updating from 0.17.0** needs no changes, and the database stays as it is. Coming from 0.16.1 or earlier, read the [0.17.0 list](#0170---2026-12-23) first. Two things are worth a look afterwards:

1. **Do you use Torrent sort with javinizer-go?** The setup guide left out settings Javbuddy needs. Compare yours with the [full list](docs/getting-started.md#javinizer-go-settings).
2. **Does a movie appear twice, once under its whole folder name?** Rescans no longer add such movies, but the ones already there stay. Delete the extra one with **Delete files from disk** unchecked, because both use the same folder ([how](docs/library-guide.md#importing-an-existing-collection)).

### Added

- **A warning at startup when the image cache folder also holds files you want to keep (#317).** Javbuddy logs one when `DataProtection__KeysPath` is inside `ImageCache__Path`, or when a symbolic link puts the data, object store, backup or app folder in it. Cache cleanup leaves those files alone, but emptying the cache folder by hand would delete them. Nothing stops working; to get rid of the warning, give `ImageCache__Path` a folder of its own.
- **A notice on every page while database maintenance keeps saves waiting (#428).** While the SQLite database is rebuilt (the weekly Database Maintenance task, or **Compact database** on System → Tasks), every open tab says so in the header, or at the bottom of the window on a phone, until it's over. Before, you only found out when a save gave up after 30 seconds. On PostgreSQL maintenance doesn't block saves, so there is no notice.
- **Discover can scan 18 more studio sites.** Attackers, BeFree, Chijo Heaven, Das!, E-BODY, Fitch, Hajime Kikaku, HHH Group, Honnaka, Madonna, M Girls' Lab, Muku, M's Video Group, OPPAI, PREMIUM, ROOKIE, Tameike Goro and WANZ FACTORY join S1, MOODYZ, kawaii and Idea Pocket. Like those, each is off until you enable it in Settings > Metadata > Studio sources, where a few have a shorter name: ChijoHeaven, Das, HHH, MkoLabo (M Girls' Lab), MVG (M's Video Group) and Wanz.
- **Discover has search, filters and sorting.** Search by code, title or actress; show only released or upcoming titles, only the studios you pick, or with **My actors** only releases crediting an actress in your library. Sort by release date, when it was found, code or how many of your actors it has, and turn off **Group by studio** for one combined list. The view is remembered in your browser.

### Changed

- **A movie you track but don't own is now called Wanted everywhere.** The status buttons, legend and counts on Movies and actor pages, posters, the movie page's badge and its Mark as Wanted button, deleted-movie history, System → Statistics, the Actors page's Wanted column and "Wanted movies" chip and the Library Rescan texts said Missing, while the API, MCP and r18.dev views already said Wanted. The Missing pages keep their name.
- **Torrent sort's Preview step warns when Javbuddy won't be able to read the planned layout (#226).** It names the javinizer-go settings to change, for a movie nested one folder too deep, a folder whose name isn't read as the movie's code, and poster, fanart, screenshot or trailer names Javbuddy doesn't pick up. Before, only the folder name was checked. You can still organize.
- **Discover's Scan Now is beside the page title**, and the studio logos start as one row (two on a phone) with a button that shows the rest.
- **An actor's page loads the whole filmography faster on SQLite (#428).** It looks up the actor's movies by index instead of checking every movie in the library: about 3 ms instead of 50 at 30,000 movies. PostgreSQL already did.
- **The Movies filter options load faster on SQLite (#428).** The youngest and oldest age to filter on are worked out once per actor instead of once per movie they are in: about 270 ms instead of 385 for all filter options of a 30,000-movie library. The Scenes filters use the same query.
- **A movie's scenes, highlights and apexes load with fewer queries (#428).** The clips and their casts were read twice. Movie Detail and the clip editor now take 18 queries for them instead of 27 on SQLite, and 15 instead of 27 round trips on PostgreSQL; the Scenes, Highlights and Apexes walls gain the same way.

### Fixed

- **Movies, Actors, Missing and the other card grids no longer stay blank after a lost connection.** When the connection dropped while cards were loading, or you scrolled before it was back, a grid stopped loading until you reloaded the page. (#475)
- **A library rescan no longer adds a movie twice when its folder name has more than the code (#477).** A folder named `ABCD-123 [Studio] - Title (2024)` or `ABCD-123-F` was added as `ABCD-123` and again under its whole name. It's now added once, as `ABCD-123`, or not at all when either is already tracked. Second movies added earlier stay: delete them with **Delete files from disk** unchecked, as they share the real movie's folder ([how](docs/library-guide.md#importing-an-existing-collection)).
- **A site name or release date in front of a folder's code is no longer taken for the code (#477).** `hhd800.com@ABCD-123` was added as `hhd800` and `2024-01-05 ABCD-123` as `2024-01`; both are now read as `ABCD-123`. `heydouga-4017-123` and `10musume-010120-01` keep their last number. A movie added earlier under such a wrong code goes back to Wanted at the next rescan, and can then be deleted.
- **Deleting such a second movie with its files can no longer delete the real movie's folder (#477).** That was already refused, except when the two codes differed in zero-padding, e.g. `SAVR-1195` in the folder `SAVR-01195 [Studio]`.
- **A movie is read from the folder named after its code when a longer-named one exists too (#477).** With `ABCD-123` and `ABCD-123-F` inside a studio folder or in different library folders, `ABCD-123` could show the other folder's video.
- **Actor Photos: jumping to the bottom of a large collection shows the photos there right away.** The page used to load every photo in between first, which took 20 seconds and more with 10,000 photos, and it got slower the further you scrolled. It now keeps only the photos around the visible part of the page loaded. (#471)
- **The docs now list all the javinizer-go settings Javbuddy needs (#226).** The setup guide only mentioned `folder_format` and `file_format`. With just those, javinizer-go couldn't open `/downloads`, sorted movies showed up without a video, metadata or artwork, and multi-part movies couldn't be sorted at all. If you followed it, copy the [new settings](docs/getting-started.md#javinizer-go-settings) and remove `file_format: <ID>`.
- **Discover's scan messages no longer stay until the next scan.** The scan result and a scan error can be closed, and a cancelled scan leaves no message behind. **Import actors** does the same, with a close button on each notice.
- **Discover shows actresses a studio's site lists without a link.** A name the site printed as plain text was left out of the release's cast.
- **A Discover scan no longer fails when a new code is listed twice.** Two sites, or one site's released and pre-order lists, naming the same new release made saving fail and lost the whole scan's results. The first listing is now kept.
- **Movies in several parts can be edited and sorted again (#478).** With javinizer-go 1.5.2 or later, saving a multi-part movie in Torrent sort's Review step failed with a 409 ("result set of family … changed during save"). Sorting it failed the same way when Javbuddy had to correct its poster-crop setting first. Javbuddy now saves such a movie once, for all its parts, including one you gave the right code with Fix match. A value you took from another source for one part is kept when sorting. An edit made in javinizer-go in the meantime is still reported, not overwritten.

## [0.17.0] - 2026-12-23

**Before you update from 0.16.1 or earlier**

Most setups that use the image's own paths (`/data`, `/cache`, `/objects`) on volumes need no changes. Check these first:

1. **Make a backup** on System → Backups and download it. The database upgrade is one-way, so that backup is your way back to the old version. 0.17.0 also writes one itself before it changes anything, listed as *Pre-upgrade* ([Upgrading](docs/getting-started.md#upgrading)).
2. **Docker: is one of your storage paths relative or under `/app`, without a volume there?** This means the SQLite file in `ConnectionStrings__Default`, `Data__Path`, `Backup__Path`, `DataProtection__KeysPath`, `ImageCache__Path` and `ObjectStore__Path`. Those files exist only inside the old container, and `docker compose up` deletes it. Copy them out *before* you update: `docker stop javbuddy`, then `docker cp javbuddy:/app/. ./old-app`. 0.17.0 refuses to start until the path is absolute and on a volume.
3. **Is your image cache folder the same as, or a parent of, your data, object store or backup folder?** For example `ImageCache__Path=/data` with `ObjectStore__Path=/data/objects`. 0.17.0 refuses to start and names both paths. Give `ImageCache__Path` a folder of its own; the cache rebuilds itself.
4. **`:latest` now means the newest release.** It used to be rebuilt on every change. For unreleased builds use `:edge`.
5. **Scripts, MCP clients and prompts:** many REST routes, field names and values changed, and so did MCP tool names and arguments. A key in the URL (`?apikey=`) no longer works; send it in the `X-Api-Key` header or as `Authorization: Bearer <key>`.
6. **Dashboards and alerts:** five Prometheus gauges have new names, and the `status` label of `javbuddy_movies` is now `wanted` or `got`.
7. **Reverse proxy on a public address:** list it in `ForwardedHeaders__KnownProxies`. A proxy on the same host, Docker network or LAN needs nothing.
8. **Jellyfin configured by environment variables:** the Enable checkbox saved in Settings now applies. Set `Jellyfin__Enabled=true` to keep it on.

After the update: backups made before it, and on SQLite the *Pre-upgrade* backup too, can contain your Prowlarr API key in old download links (see Security below). Delete them once you no longer need them, or regenerate the key if you ever shared one.

Search this section for "Breaking" for the exact changes.

### Added

- **[Compatibility and versioning](docs/compatibility.md): what SemVer protects from 1.0 on (#255).** It lists what only changes backward-compatibly within a major version: `/api/v1` (additive changes only; a response enum may gain values, so a client should tolerate one it doesn't know; a breaking change goes to `/api/v2`), the MCP tool names, arguments, argument values and result shapes, setting names (a renamed one keeps working with a startup warning until the next major version), the media, download, DeoVR and image addresses, `/healthz/live` and `/healthz/ready`, the `/metrics` series in the Metrics table, the `.nfo` elements Javbuddy writes (now documented in [Local library format](docs/local-library-format.md#what-javbuddy-writes)), the object-store layout, backups (any older one restores, a newer one is refused), the Docker image tags and upgrading from any earlier version straight to the latest. It also says what isn't covered: the database schema, the web UI and its addresses (the actor pages, addressed by display name, included), log and error message text, and the app's internal code. `Data__Path` is now documented precisely: it sets the data folder only with PostgreSQL and has no effect with SQLite.
- **Backups record a format version (#255).** A new backup's `backup.json` has `"FormatVersion": 1`; backups made before it count as version 1 and restore as before. A backup whose format is newer than the running version reads is refused on Restore and Import with a message to update Javbuddy, as a backup from a newer database schema already was.
- **Reverse-proxy and operations docs (#282).** [`docs/reverse-proxy.md`](docs/reverse-proxy.md) covers nginx, Caddy and Traefik: the WebSocket upgrade Blazor Server needs, forwarded headers, body-size and timeout settings for API photo uploads and video streams, and the paths an authenticating proxy has to exempt (`/deovr`, `/mcp`, `/api`, the health probes and `/metrics`). [`docs/operations.md`](docs/operations.md) covers resources (ffmpeg memory, large libraries), logs and how to raise their level, health and metrics, manual restore, where the data lives, and uninstalling. Both state that Javbuddy must be served at the root of a host: **sub-path hosting (`https://host/javbuddy/`) isn't supported in 1.0.**

- **Third-party license notices ship in the Docker image (#271).** A new [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) lists every bundled component with its license and source: FFmpeg (LGPL-2.1+, with the pinned tarball, checksum and configure line), BusyBox (GPL-2.0), the Ubuntu and NuGet native libraries, the NuGet packages and the vendored web assets. The image now carries it, Javbuddy's `LICENSE`, FFmpeg's license files, each copied library's distro copyright file, and SkiaSharp's and SQLite's license files under `/usr/share/licenses/`, plus the GPL/LGPL texts under `/usr/share/common-licenses/`. The image's `org.opencontainers.image.licenses` label no longer claims plain MIT: it is `MIT AND LGPL-2.1-or-later AND GPL-2.0-only AND LicenseRef-Third-Party-Notices`, the last standing for the other licenses the notices list.

- **Container health check, `UMASK`, and a temp folder on the data volume (#285).** The image now has a `HEALTHCHECK` on `/healthz/live` (also in `docker-compose.yml`), so `docker ps` and `depends_on: condition: service_healthy` see a hung instance. `UMASK=002` makes the files and folders Javbuddy creates group-writable, so the shared-group recipe in the getting-started guide works; the default `022` is unchanged. SQLite's temporary files (the `VACUUM` copy) go to `/data/tmp` (`SQLITE_TMPDIR`) instead of the container's writable layer (the weekly database maintenance now checks free space there, not in `/tmp`), and stale `javbuddy-*` temp leftovers from a crashed run are removed at start. The docs show `read_only: true` with a sized `tmpfs: /tmp`.

- **Javbuddy now backs up the database before it upgrades it (#283).** When a new version has migrations to apply to an existing database, it first writes a pre-upgrade backup (`javbuddy-pre-upgrade-….zip` in the backup folder, listed as **Pre-upgrade** on System → Backups), even with `Backup__Enabled=false`, so an upgrade that fails halfway or a data fix-up that goes wrong can be undone without losing what changed since the last automatic backup. Like pre-restore backups, retention never deletes them. If that backup can't be written (a full disk, a backup folder it can't write to), Javbuddy refuses to start and leaves the database as it was, rather than upgrading without a safety net; the previous version still runs on it. On PostgreSQL only the new version (or a later one) can restore this backup, so to be able to go back to the old version, make a backup with it before upgrading. See [Upgrading](docs/getting-started.md#upgrading).
- **API: a few additions found in the same sweep (#279).** `POST /tags` answers its 201 with a `Location` header, as movies, actors and photos do, pointing at the new `GET /tags/{id}`. A movie's versions (`versions`, `/movies/{id}/files`) and the `primary` version in `/movies/status` give `width` and `height` in pixels next to the `resolution` string. `GET /movies/{id}`, `/movies/by-code/{code}` and `/movies/options` add `genreItems` (`{name, parent, value}`) next to `genres`, so a client can show a subtag's parent and send `value` to the `genre` filter without building a `Parent##Name` string.
- **Actor Detail can play or shuffle all of an actor's apexes, highlights or scenes.** Each of the three clip sections has Play all and Shuffle buttons like the Scenes wall's, which play every clip of that section, not just the cards loaded so far, with Next and Previous, closing after the last. Clips of movies without a local video file are left out; Shuffle picks a new random order on every click.
- **API: `GET /nfo/push/{id}` follows a bulk .nfo push (#293).** `POST /nfo/push` now answers its 202 with a `Location` to it. It gives the push's `status` (`running`, `succeeded`, `failed`), `processed` out of `movieCount`, and once it has succeeded how many .nfo files were `written`, skipped, still drifting or `failed`. The last 20 pushes are kept, until Javbuddy restarts.
- **Compact database, on System → Tasks (#422).** The new button in the Database Maintenance row rebuilds the SQLite database file however little space is free, so that data you deleted is no longer in the file or in new backups; existing backups keep it. The weekly run still only does this when at least 10% of the file is free. The run fails with a message when the disk has too little room. PostgreSQL has no such button: its maintenance doesn't rewrite the files.

### Changed

- **Backups of a large PostgreSQL library take about a third less time (#415).** SQLite no longer parses the same insert again for every row copied into the backup file, and the rows are saved in smaller batches. The backup itself is the same as before.
- **Cleanup's Delete dialog lists the files it removes (#303).** It shows the movie's folder, every file in it and the space that frees, as Movie Detail's does, and says so when there is no folder on disk. It is now the same dialog as the other deletes: Esc or a click outside cancels (not while the delete runs), Cancel has the focus when it opens, and screen readers announce it as a dialog. What gets deleted is unchanged.
- **The Tags page's rename box has an accessible name (#303).**
- **Breaking (API and MCP): a movie write can answer 409 (MCP: `Conflict: …`) when the movie was changed elsewhere (#302).** This applies to `status`, `favorite` and the `/api/v1/movies/{id}` writes that could already be refused with a 422: delete, `metadata`, `files/{fileId}`, `broken-bframes`, `review/*`, `actors`, `cast`, `tags` and `metadata/javinizer/apply`. Read the movie again and retry. Nothing was saved, also when `files/{fileId}` (MCP: `set_movie_version`) sets several things at once. Such a write used to overwrite the other change. An actor edit, alias change or merge that keeps losing to changes made elsewhere also answers 409.
- **Movie Detail asks the database less (#364).** The check for missing screenshots and previews works from the clips the page has just loaded instead of reading each kind again, the actor tag library is only read for the clip cards when a clip has actor tags, and the library roots saved on Settings → Metadata are kept in memory until they are saved again, rather than read for every poster, image and generated clip.
- **Movie Detail and Actor Detail no longer repeat the same queries (#414).** Movie Detail looks up its highlights' trickplay together instead of one highlight at a time and reads the clips' casts and actor tags once, so a movie with 40 highlights takes 46 queries instead of 212 for the page and 7 instead of 134 once it is live (on PostgreSQL). Actor Detail's Scenes, Highlights and Apexes sections load their first cards together: 52 queries instead of 85, then 58 instead of 97. The Scenes wall, too, checks a page's highlights for missing trickplay in one query.
- **The Movies filter options, and the first movies on an actor's page, load faster (#418).** The cup sizes to filter on are looked up per release only for actors whose cup size changed over time, which takes the filter options of a 30,000-movie library from about 475 to 205 ms on PostgreSQL and from 515 to 355 ms on SQLite; the Scenes, Highlights and Apexes filters use the same query. On SQLite, Actor Detail and the Movies actor filter find an actor's movies by index instead of checking every movie in the library, so the first movies take about 2 ms instead of 43.
- **Open tabs query the database far less while tasks run (#291).** The sidebar's active-task indicator and System → Tasks no longer re-read the task runs on every progress tick (about once a second per running task) or on every update of a short-lived activity (each percent of a trickplay backfill, each actor of a batch enrichment): the new progress comes with the notification, and activities are read from memory. They still reload when a run starts, ends or is cancelled, at most one reload at a time, and System → Tasks reads every task's last runs in one query (plus one for the latest successes when a task's last two runs didn't succeed) instead of one or two per task. A reload that fails (a locked database) is tried again a few seconds later, up to twice. The Tasks page no longer polls every 2 s while a task runs, since progress is pushed; the relative times on it ("2 minutes ago") now only move on the next update. The sidebar no longer queries whether discovery is on at every navigation: the answer is kept in memory until the discovery sources are saved. The Scenes wall reloads its cards at most once a second while clip media is being generated for a movie on screen, instead of once per generated clip.
- **`/metrics`: the image cache, library composition and last-backup gauges refresh at most once an hour (#291).** While `/metrics` is scraped, the image cache gauges (a walk of every file in the cache), the library composition gauges (three scans of every movie file) and the last-backup gauge (opens every backup archive) are refreshed at most once an hour instead of every minute, so they can now lag up to an hour (one that fails, or is skipped while a backup is being made, is tried again on the next pass); the movie and actor counts still refresh every minute, and the last-backup refresh no longer waits for a backup in progress.
- **API and MCP: `GET /system/status` and `get_system_status` reuse their answer for 30 seconds (#291).** They used to live-test every configured integration (and asked Prowlarr for its disabled indexers) on every call, so a monitoring script polling them hammered Prowlarr, qBittorrent, Jellyfin and the rest. Calls that arrive while the answer is being worked out share it, and the 30 seconds count from when it was finished. System → Status in the UI still tests live.
- **Reverse proxies: `X-Forwarded-Proto/Host/For` are now read by ASP.NET Core's forwarded-headers middleware, and only from a trusted proxy (#282).** Javbuddy used to read `X-Forwarded-Proto`, from any client, in the two places that built absolute links (DeoVR's JSON and the OpenAPI document's server), and left `Request.Scheme`, the host and HTTPS detection (HSTS) alone. The headers are now applied to the request itself, first in the pipeline, so all of those are right behind a proxy that terminates HTTPS, and a wrong-key warning logs the real client address. They are believed only from loopback and private-network addresses (`10/8`, `172.16/12`, `192.168/16`, `fc00::/7`, …) by default, which is where a proxy on the same host, Docker network or LAN connects from, so a proxy there needs no setup; one connecting from a public address is ignored until you list it in `ForwardedHeaders__KnownProxies` or `ForwardedHeaders__KnownNetworks` (comma-separated or `__0`, `__1`, …; setting either replaces the default). `ForwardedHeaders__Enabled=false` turns it off. `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` isn't needed; set anyway, the same trust applies and the headers are read once. See [Reverse proxy](docs/reverse-proxy.md).
- **Smaller image, tidier `.dockerignore` (#285).** Only `bootstrap.min.css` of the vendored Bootstrap ships now (the JS, RTL, grid, reboot and utilities variants and all source maps were unused), the template leftovers in `app.css` are gone, and the browser theme colour matches the app's accent. `.dockerignore` patterns now match in sub-folders, so a local build no longer uploads the dev database, the r18.dev dump, dev settings files or the test projects.
- **Quick start: the compose file now runs Javbuddy as `PUID:PGID` so bind mounts are writable on the first start (#268).** The image runs as UID `1654`, and the quick start's `./data`, `./cache` and `./objects` bind mounts were either created by Docker as `root` or by you as your own user, so the first start failed with `SQLite Error 14` (and the getting-started guide wrongly said folders you create work as they are). `docker-compose.yml`, the README and the getting-started guide now set `user: "${PUID:-1000}:${PGID:-1000}"` and tell you to run `mkdir -p data cache objects` first; set `PUID` and `PGID` (`id -u`, `id -g`) to the owner of your folders and library. Without a `user:` setting (named volumes, Kubernetes) the image still runs as UID `1654`.
- **MCP: tool results now carry the JSON as text too (#257).** Every successful tool result has two text blocks, the one-line summary first and then the same compact JSON as `structuredContent` (camelCase names, as in the REST API, with Japanese text left unescaped rather than as `\uXXXX`), as the MCP spec recommends for structured content. A client that forwards only `content` to the model used to see just the summary ("12 of 3000 movies (from 0).") and no ids or codes to chain calls with. Tool errors are unchanged: one text block.
- **Breaking (MCP): tool names, argument schemas, gating and result sizes settled before 1.0 (#280).** Tools that did two things are split, every argument with a fixed set of values is an `enum` in the tool's input schema, list results are smaller, and errors name what they point at. Every tool and argument change:
  - `bulk_triage_tags` (`tagIds`, `action`) → `approve_tags` (`tagIds`), on by default and no longer marked destructive, and `ignore_tags` (`tagIds`), which deletes the tags and keeps metadata from adding them again and is now offered only with `Mcp__AllowDestructive=true`, like `delete_tag`. With the default settings an assistant can no longer ignore (delete) tags.
  - `set_favorite` (`kind`, `id`, `isFavorite`) → `set_movie_favorite` (`movieId`, `isFavorite`), answering the movie's compact state, and `set_actor_favorite` (`actorId`, `isFavorite`), answering the actor; each now declares its output schema.
  - Every list tool (`list_movies`, `find_clips`, `list_actors`, `get_actor_missing_releases`, `list_tags`, `browse_catalog`, `list_discovery_candidates`, `get_download_history`, `get_deleted_movies`, `list_client_torrents`) takes `take` 1-100, default 25 (it was 1-500, default 50); a bigger `take` is an invalid-arguments error. The REST API's limits are unchanged.
  - `get_actor_photos` takes `skip` and `take` (1-100, default 25) and returns `photos` as a page (`items`, `total`, `skip`, `take`) instead of the whole gallery; `albums` still lists every album.
  - `search_releases` returns the 50 releases with the most seeders and a new `total`, how many Prowlarr found; only the releases returned get a `releaseId` for `grab_release`.
  - These arguments now list their values as an `enum` in the input schema, spelled as in the REST API: `status` of `set_movie_status`, `bulk_update_movies` and `list_movies` (`wanted`, `got`); `sort` of `list_movies` (`added`, `title`, `code`, `size`, `bitrate`, `status`, `release`, `runtime`, `favorites`, `scenes`, `highlights`, `apexes`, `cast`); `kind` (`scene`, `highlight`, `apex`) and `sort` (`release`, `added`) of `find_clips`; `sort` of `list_tags` (`name`, `most-used`, `least-used`, `newest`); `status` (`all`, `untracked`, `wanted`, `got`), `vr` and `compilation` (`any`, `only`, `exclude`) of `browse_catalog`; `contentType` of `update_movie_metadata` and `set_movie_version` (`censored`, `uncensored`, `decensored`); `action` of `review_movie` (`snooze`, `blacklist`, `unblacklist`, `reviewed`); `status` of `list_client_torrents` (`all`, `downloading`, `finished`, `paused`, `error`); and each of `apply_movie_metadata`'s `fields`. The server still takes another case (`GOT`), but a number is now refused, and any other value is an invalid-arguments error listing the values. `run_task`'s `slug` stays free text.
  - A tool error now names what it points at: a name conflict gives the id of the album, tag or actor it clashes with (`Conflict: The actor already has an album with this name. (albumId 12)`), as `create_actor_album` and `create_tag` promised, and an invalid-arguments error names the arguments (`(arguments: take)`). Errors stay a single text block with no `structuredContent`, since the tool's output schema describes only its successful result.
- **Breaking (MCP): `list_missing_movies` is removed (#308).** Use `list_movies` with `status: "wanted"`, `sort: "release"` and `desc: false` (`desc: true` for newest first; without `desc` the release sort is newest first). It lists the same movies, with more fields each. One difference: oldest first, movies without a release date now come last instead of first. `GET /api/v1/movies/missing` and the Missing page are unchanged.
- **Breaking (MCP): an id argument is named after what it names, and one that takes several is plural (#308).** Some tools took a bare `id` where others took `movieId` or `actorId`. Update saved prompts and scripts that name these arguments; the old names no longer work, and a call that uses one gets an error naming the argument to send. Tool names, results and the REST API are unchanged (a result's own id is still `id`).
  - `id` → `movieId`: `get_movie`, `get_movie_nfo_status`, `get_movie_clips`, `set_movie_status`, `set_movie_favorite`, `tag_movie`, `untag_movie`, `update_movie_metadata`, `fetch_movie_metadata`, `rescan_movie`, `review_movie`, `set_broken_bframes`, `delete_movie`.
  - `id` → `actorId`: `get_actor`, `update_actor`, `set_actor_favorite`, `delete_actor`.
  - `id` → `tagId`: `update_tag`, `delete_tag`.
  - `id` → `candidateId`: `get_discovery_candidate`, `add_discovery_candidate`, `dismiss_discovery_candidate`.
  - `ids` → `downloadIds`: `remove_download`.
  - `sourceId` → `sourceActorId` and `targetId` → `targetActorId`: `merge_actors`.
  - `sourceIds` → `sourceTagIds` and `targetId` → `targetTagId`: `merge_tags`.
- **Breaking (MCP): `move_actor_photo` takes a photo out of its album only when told to (#426).** It needs either `albumId`, to move the photo into that album, or the new `removeFromAlbum: true`, to take it out of its album. With neither or both it answers an invalid-arguments error and changes nothing. Leaving `albumId` out (or sending it as `null`) used to take the photo out, and so did a misspelled `albumId`, since arguments a tool doesn't know are ignored. Update saved prompts and scripts that leave `albumId` out to send `removeFromAlbum: true`. The REST API is unchanged.
- **MCP: a tool call without a required argument says which one is missing (#308).** The error names it and lists the arguments the tool takes, instead of "An error occurred invoking …".
- **Breaking (Docker): `:latest` now follows releases, not every push to `main` (#258).** The image used to be republished as `:latest` on every merge to `main`, so a compose file on `:latest` ran unreleased code, including database migrations that can't be undone. `:latest`, `:X.Y.Z`, `:X.Y` and `:X` are now published only when a release is published, and a pre-release gets only its full version tag. Builds of `main` are published as `:edge` and `:sha-<short>`. If you want the old behaviour, change your image to `ghcr.io/javbuddy/javbuddy:edge`; otherwise keep `:latest` or pin `:X.Y.Z`. The README, `docker-compose.yml` and the Upgrading guide describe both channels.
- **Breaking (API and MCP): one naming sweep across `/api/v1` before 1.0 (#279).** Routes, fields and parameters that did the same thing in different ways now do it one way (the conventions are listed in `docs/architecture.md`). Every wire change:
  - `DELETE /queue` with a JSON body → `POST /queue/remove` with the same body (`{"ids": […]}`). `DELETE /queue/{id}` stays.
  - `PUT /movies/{id}/favorite` and `PUT /actors/{id}/favorite` take `{"value": true|false}` instead of `{"isFavorite": …}`, as `PUT /movies/{id}/broken-bframes` already did (schema `FlagRequest`, replacing `MovieFavoriteRequest`, `ActorFavoriteRequest` and `BrokenBFramesRequest`). A missing `value` is a 400 on `value`.
  - `POST /movies/{id}/review/blacklist` and `POST /movies/{id}/review/unblacklist` → `PUT /movies/{id}/review/blacklisted` with `{"value": true|false}`, answering the movie (200) instead of 204. `review/snooze` and `review/reviewed` stay. The MCP `review_movie` tool is unchanged.
  - Tags: `parentId` → `parentTagId` in `/tags`, `/tags/tree`, the tag write responses and a movie's `tags` (as requests already called it); `createdAt` → `addedAt` in `/tags` and `/tags/tree`, as movies and actors call it. The MCP tag tools return the same names.
  - `limit` → `take` on `GET /search`, `GET /catalog/suggest` and `GET /catalog/releases/{code}/related` (same ranges and defaults; a bad value is a 400 on `take`). The MCP `search_library` tool takes `take` in place of `limit` too, as every other MCP list tool does.
  - `favorite=false` on `GET /movies`, `GET /actors` and `GET /clips` (and the MCP `list_movies` and `list_clips` tools) lists the movies, actors or clips that aren't favorites, where it used to be a 400.
  - `desc` on `GET /movies`, `POST /movies/query`, `GET /actors/{id}/movies` (and MCP `list_movies`) now defaults to the sort's natural direction, the same whether `sort` is sent or left out: ascending for `title`, `code` and `status` (A–Z, wanted first), descending for every other sort (dates, size, bitrate, runtime and the counts: newest, largest or most first), as the Movies page's Sort menu picks. An explicit `sort=added` used to sort oldest first while leaving `sort` out sorted newest first, and every explicit sort without `desc` sorted ascending; `sort=added`, `size`, `release`, `favorites`, `scenes` and the other date, size and count sorts now sort descending unless `desc=false` is sent. Leaving `sort` out still sorts newest added first.
- **Breaking (API and MCP): an unknown actor or tag id on a movie write is now a 404 (#279).** `POST /movies/{id}/actors`, `DELETE /movies/{id}/actors/{actorId}`, `POST /movies/{id}/tags` and `DELETE /movies/{id}/tags/{tagId}` used to check only the movie, so an actor or tag id that names nothing came back as a 422 with the service's message or a 200 that changed nothing. They now answer 404 ("No actor has the id …" / "No tag has the id …") before writing, as the API documents. `POST /movies/bulk` answers 404 for an unknown id in `addTagIds` or `removeTagIds` (it was a 422), and still changes no movie. The MCP tools `link_actor`, `unlink_actor`, `untag_movie` and `bulk_update_movies` return the same not-found error.
- **Breaking (API and MCP): the API key is no longer read from the `?apikey=` query string (#279).** `/api/v1` and `/mcp` accept it only in the `X-Api-Key` header or as `Authorization: Bearer <key>`; a key in the URL, even the right one, is now a 401, and the 401 no longer suggests sending it there. URLs end up in reverse-proxy access logs, browser history and shell history, and the key allows deleting library folders. Each wrong key is now logged at Warning with the caller's address and the path, never the key.
- **Breaking (API and MCP): every enum in `/api/v1` now uses one spelling, camelCase names, and numbers are refused (#256).** A movie's status was `"Got"`/`"Missing"` in movie lists, details, search and the deleted-movie history but `"got"`/`"wanted"` in `/movies/status`, `/parse` and the catalog; it is now `wanted` or `got` everywhere: in responses, in request bodies (`PUT /movies/{id}/status` and `POST /movies/bulk` take `{"status":"wanted"}`), in the `status` query parameter of `GET /movies` (which took `got`/`missing`) and in the `/movies/query` filter. The value changes are:
  - movie status (`status`, `previousStatus`, the `/movies/query` filter's `status`): `Missing` → `wanted`, `Got` → `got`;
  - content type (`contentType`, also in the `/movies/{id}/metadata` and `/files/{fileId}` PATCH bodies): `Censored`/`Uncensored`/`Decensored` → `censored`/`uncensored`/`decensored`;
  - .nfo drift (`nfoDrift`, `direction`, `drift`): `None`/`JavbuddyChanged`/`ExternalEdit`/`BothChanged`/`Unreadable` → `none`/`javbuddyChanged`/`externalEdit`/`bothChanged`/`unreadable`;
  - discovered release status: `New`/`Dismissed`/`Added` → `new`/`dismissed`/`added`;
  - task run status: `Queued`/`Running`/`Succeeded`/`Failed` → `queued`/`running`/`succeeded`/`failed`;
  - the `/movies/query` filter values: resolutions `sd`, `hd`, `fourK`, `eightK`; scan types `progressive`, `interlaced`; features `hasSubtitles`, `hasTrailers`, `multipleVersions`, `unmatchedActors`, `missingCast`, `brokenBFrames`, `favorites`, `hasFavoriteScene`, `vr`, `hasFavoriteActor`, `hasRetiredActor`, `metadataIncomplete`, `hasUnidentifiedActor`, `hasTrickplay`; content types as above; .nfo drift `javbuddyChanged`, `externalEdit`, `bothChanged`, `unreadable`; transgender `any`, `only`, `exclude`.
  In JSON bodies the names are matched exactly: the old PascalCase spellings, which used to be read too, are a 400, an integer such as `"status": 1` or `"1"` is a 400 instead of being read as the value with that number, and so are comma-joined names such as `"sd, hd"`, which used to be read as a single, different value. Query parameters (`GET /movies?status=` takes any case, but `?status=1` is a 400), MCP arguments and the `contentType` field of the PATCH bodies are read in any case. The MCP tools' structured results use the same values, and `set_movie_status`, `bulk_update_movies` and `list_movies` take `wanted` or `got` instead of `Got`/`Missing`. Enums that were already lowercase (`/movies/status`, downloads, clips, photos, tag bulk actions) are unchanged.
- **Integration environment variables now apply field by field (#281).** Each of `Javinizer__*`, `Prowlarr__*`, `Jellyfin__*`, `QBittorrent__*` and `ChallengeSolver__*` overrides and locks only its own field on Settings > Connections, and the rest comes from what you saved there; the integration counts as configured when the result has a URL and a key. Before, they only took effect when both the URL and the key were set, and anything less (a lone `Prowlarr__ApiKey`, or `Jellyfin__ExternalUrl` on its own) was silently ignored. So a secret can now live in the environment while the URL is entered in the UI. The forms list the variables that lock a field, Save stays available for the other fields, and environment values are never written to the database. One difference for existing setups: with the Jellyfin URL and key in the environment, the Enable checkbox saved in the UI now applies (it used to be ignored and greyed out); set `Jellyfin__Enabled` to lock it. The rule, with which keys are per field and which are environment-only, is in `docs/configuration.md` ("Precedence").
- **`FlareSolverr__BaseUrl` and `FlareSolverr__MaxTimeoutMs` are now `ChallengeSolver__BaseUrl` and `ChallengeSolver__MaxTimeoutMs`, and `Javinizer__ApiToken` is now `Javinizer__ApiKey` (#281).** The solver works with Trawl too, and every other integration names its key `ApiKey`. The old names keep working when the new one is unset, with one warning at startup naming each old name and its replacement; rename them before they are removed. Outgoing requests now identify as `Javbuddy/<version>` instead of always `Javbuddy/1.0`.
- **Switches set by environment variable also accept `1`/`0`, `yes`/`no` and `on`/`off` (#281).** `DeoVr__Enabled=1` or `Mcp__AllowDestructive=yes` used to count as unset; any of these, in any case, now works alongside `true`/`false`. Numbers are always read with a `.` decimal point: under a German or other locale (`LANG=de_DE.UTF-8`), `ImageCache__TtlHours=1.5` was read as 15 hours. A value that doesn't parse, such as `ImageCache__Mode=localmovie`, is still ignored, but now logs a warning at startup naming the variable and the values it accepts.
- **Breaking for dashboards and alerts: five Prometheus gauges are renamed, since `_total` is reserved for counters (#281).** `javbuddy_movies_total` is now `javbuddy_movies` and `javbuddy_actors_total` is now `javbuddy_actors`; `javbuddy_library_video_codec_total`, `javbuddy_library_video_resolution_total` and `javbuddy_library_video_container_total` are now `javbuddy_library_video_files_by_codec`, `javbuddy_library_video_files_by_resolution` and `javbuddy_library_video_files_by_container`, with the same labels. Update any dashboard or alert that uses the old names. Every Javbuddy series and its labels is now listed in `docs/configuration.md` ("Metrics"), and a test pins the names `/metrics` exposes, so they stay stable from 1.0 on.
- **Breaking for dashboards and alerts: the `status` label of `javbuddy_movies` is now `wanted` or `got`, spelled as in the REST API and MCP (#357).** It was `Missing` or `Got`. Label values are case-sensitive, so update any dashboard or alert that selects on them: `status="Missing"` → `status="wanted"`, `status="Got"` → `status="got"`.
- **Importing a big library, and "Apply rules to library", no longer slow down and balloon in memory as the library grows.** The daily Library Rescan used to reload every actor, alias and tag for each movie it imported or found, so a first import of thousands of folders did tens of millions of row reads; it now loads them once per batch of 100 movies. "Apply rules to library" on the Tags page held every movie and scene tag link in memory at once; it now holds one batch at a time. The results are the same (#289).
- **Editing an actor no longer re-links the whole library's cast (#278).** Renaming an actor, adding or removing an alias, merging, deleting, creating or importing one used to re-resolve the cast of every movie and load every cast link, so each click got slower as the library grew. It now looks only at the movies the actor is linked to or whose cast names one of the actor's names, and writes only the links that change; the result is the same as the full pass, which remains for library-wide actions such as the actor scan.
- **The Movies page's filter lists load once instead of on every visit, and the Actors page and the API's actor list read only what they show.** The Movies page used to recompute every studio, genre, codec, actor and slider bound on each visit (about 0.15 s at 10,000 movies, 0.5 s at 30,000), and again about every 2 seconds in each open tab during a long Library Import. They are now kept for up to 30 seconds and dropped as soon as a movie, actor, tag or clip is saved, and during an import a tab re-reads them at most every 8 seconds while its counts and grid keep refreshing. The Actors page and `/api/v1/actors` (and the MCP actor list) loaded and filtered every actor in memory for every page; the database now filters them and only the shown page's cards are built, so a page of 100 takes about 16 ms instead of 175 ms at 8,000 actors, and the page's first window about 40 ms instead of 180 ms. The lists, filters, counts, name order and API responses are the same as before; actors that tie on a sort and on their name now always fall back to their id.
- **Scene, highlight and apex previews load faster in a large library.** Each still or preview on a movie's page or the Scenes wall used to scan the whole image cache table to find its file, so the cost grew with the library. They now use an index, added automatically when you upgrade; the existing data is untouched.
- **Movie Cleanup builds its list much faster in a large library (#417).** Checking whether a movie's cast names a favorite actor now takes a lookup per name instead of a comparison with every favorite: with 30,000 movies the list is ready in about 0.1 s instead of 2.5–3 s. Which movies it lists, and their order, are unchanged.
- **The Tags page opens much faster in a large library.** It used to draw every tag at once, about 4 KB of page per tag (8.4 MB with 2,000 tags, and 2,000 rows for the browser and the server to keep in memory); it now draws only the rows on screen, plus a few either side, and loads more as you scroll. With 2,000 tags the page is 84 KB. The table looks and works the same. The tag list is also read from the database once instead of twice, and searching or changing the sort order now filters it on the spot instead of querying again. The Replacement Rules target tag is now picked with the same search box as elsewhere (type, then click a result) instead of a browser drop-down listing every tag name.
- **Less memory held per page and by the app as the library grows (#292).** The DeoVR group editor counts a group's matches in the database instead of loading every matching movie, and reads the filter options once when it opens instead of on every click. Actor Detail keeps only what its filmography's cards, filters and sorts need, not every movie's full row with all its clips, tags and cast. The Torrent Sort wizard no longer stays in memory until the browser tab closes. The r18.dev library snapshot behind the catalog and MCP code lookups keeps only each movie's id, code and status, and is dropped once its 10-second lifetime ends instead of staying until the next lookup. A filter list with more than 100 options (the actor Name filter, for instance) shows at most 100 rows, the selected ones first, with a line saying how many more a search would narrow, and searches only once you pause typing. A video player's decoded trickplay thumbnails are released when the player closes, rather than left to the browser's garbage collector. The Scenes wall and Actor Detail's clip sections check a page's clips for missing media in a few queries instead of several per movie. Refreshing the clips' stored actors and inherited tags after an upgrade or a big import now works through 100 movies at a time instead of one, about ten times faster (2 s instead of 25 s for 10,000 movies).
- **Actor pages render only the movies near the screen (#363).** An actor's Movies section and the Missing page used to put every movie or release in the page, thousands of cards for a prolific actor, and each change went over all of them. Both now render a window that follows the scrolling, like the Movies page. The first display of an actor page also reads only that window from the database instead of the whole filmography, which used to be read twice.
- **Typing in a dialog, drawer or filter menu no longer re-renders it on every key (#294).** Escape for dialogs, settings drawers and dropdown or toolbar menus (and Ctrl+Enter in a drawer) is now picked out in the browser, so other keys cost no round trip to the server; before, each key typed into a field there also re-rendered the whole dialog or menu, every option of an open filter list included, which was noticeable over a slow or remote connection. Enter in the header search box submits it as a form, which also works before the page has finished connecting. Movie poster cards re-render only when something they show changes, rather than every card on screen at each favorite toggle or live update. The Scenes wall measures its cards' tag rows in a batch instead of forcing a layout per card as a scroll brings new cards in, and the blurred poster placeholders are decoded a few milliseconds' worth per frame, from a cache that keeps the most recently used ones, instead of all at once. The portrait dialog checks for a custom portrait once when it opens, not on every redraw of the page behind it.
- **Breaking (API): searching for releases is now `POST /movies/{id}/releases/search` (#293).** It replaces `GET /movies/{id}/releases`, which is gone: a search asks Prowlarr and stores its results for a grab, which a GET shouldn't do. The response is the same; change the method and the path. The MCP tool `search_releases` keeps its name.
- **Breaking (API and MCP): searching a movie again replaces its earlier `releaseId`s (#293).** They used to stay valid for 30 minutes whatever came after, so a script searching many movies kept every result in memory. Now only a movie's latest search can be grabbed from, and at most 5,000 releases are held in all, the oldest dropped first; a `releaseId` that's gone is a 410, as an expired one already was. Grab before searching the same movie again, and soon after searching when a script goes through many movies.
- **Breaking (API and MCP): `GET /movies/{id}/nfo` and `get_movie_nfo_status` no longer record the drift they find (#293).** They still compare the .nfo as it is now, but change nothing. To also update the drift shown on the movie, as the GET used to, call the new `POST /movies/{id}/nfo/check`, which answers the same.
- **Breaking (API): an upload or JSON body over a size limit is now a 413 (#308).** This was a 422 on `POST /actors/{id}/photos` and `PUT /actors/{id}/portrait`: a request over its limit or over the server's free temporary space, an image in it over `ImageUpload__MaxSizeMb`, or a photo JSON body over 64 KB. A client that reads a 422 as "too large" should check for 413. Everything else keeps its 422: more than `ImageUpload__MaxBatchFiles` files, a file that isn't an image or clip, an image with too many pixels, and a URL whose image is too large or can't be fetched. The other routes already answered 413 for a body over the server's 30 MB.
- **Breaking (API and MCP): an alias another actor already has is now a 409 (#308).** `POST /actors/{id}/aliases` answers 409 with the `actorId` of the actor that has it as a name or alias, as adding and renaming an actor do; it was a 422. The MCP tool `add_actor_alias` answers `Conflict: … (actorId …)` instead of `Refused: …`. A name that's already this actor's own stays a 422.
- **Breaking (API): a photo upload request has a size limit (#293).** `POST /actors/{id}/photos` read a request of any size to disk before checking anything, so one could fill the volume. A request can now hold at most `ImageUpload__MaxBatchFiles` × `ImageUpload__MaxSizeMb` (about 10 GB with the defaults, never less than 4 GB), video clips included. One over that, or over the server's free temporary space, is refused with a 413 before it is read whole. Split a larger upload into several requests.
- **API: changes to a movie or to an actor's photos do less database work (#293).** They loaded the whole movie, or the actor's whole gallery, up to three times just to check that an id exists; that is now a lookup of the id.
- **PostgreSQL docs: don't use `Max Auto Prepare` through PgBouncer (#309).** [`docs/configuration.md`](docs/configuration.md) used to suggest it. If your connection string goes through PgBouncer and has `Max Auto Prepare`, remove it: a save that Postgres aborts because of a deadlock can then fail with `prepared statement name is already in use` instead of being retried. With a direct connection it is still a useful option. New advice: set `random_page_cost` to `1.1` on an SSD. SQLite and PostgreSQL are compared in [`Javbuddy.Benchmarks/README.md`](Javbuddy.Benchmarks/README.md).
- **Tag edits, imports and rescans no longer wait for the whole of Apply Rules to Library (#423).** Apply Rules, tag discovery and Strip Ignored Tags kept every other tag edit, movie import, rescan and .nfo sync waiting until they were done, about six minutes for 10,000 movies. They now work through the library 250 movies at a time and let whoever waits go first in between, so an edit waits about 0.2 seconds, or a few seconds right after a start. The pass itself is also much faster: 5 to 15 seconds for the same library. An edit made meanwhile is kept, and each batch uses the tags and rules as they are then. A rule you add or remove while a pass runs therefore applies to the movies still to come; run the pass again for the others. A pass that is stopped halfway leaves every movie either finished or as it was, and running it again finishes the rest. Applying the rules also no longer deletes an ignored or replaced tag that an actor still has as an actor tag.

### Removed

- **Breaking:** **`QBittorrent__SyncIntervalSeconds` is gone (#297).** The setting never took effect below a minute, the scheduler's tick, so its documented default of 30 seconds was never true. Javbuddy syncs with qBittorrent once a minute, and Activity > Queue polls it directly while open. A leftover value is ignored; you can delete it. A value above 60 no longer slows the sync down.

### Fixed

- **Loading placeholders stand still with Reduce motion on (#310).** The poster grid, scene preview and movie still placeholders kept shimmering when the system or browser asks for reduced motion; they now show a still block, as the other placeholders already did.
- **Small layout fixes.** The search buttons on Missing no longer have the browser's grey frame, a tag's usage and action buttons stay on one line on a desktop-wide window, Delete on an actor's page and Shuffle on Movies no longer wrap onto a line of their own, Compact database on System → Tasks keeps its distance from the interval, and Discover shows its title.
- **In the dark theme, links that look like buttons, badges or cards keep their own text color.** Add New on Movies and Actors was light blue on blue; it is white again, and the links in the page toolbars match the buttons beside them.
- **Movies > Tags works on a tablet-wide window.** Below 1024px each tag has its action buttons on a line of their own, as on a phone, instead of in a tall column that was partly cut off, and the list of tag views moves above the table.
- **Two small fixes on Activity and Missing.** Open qBittorrent on the queue is no longer underlined, and the Release Date header on Missing stays on one line.
- **Repairing broken B-frames works on videos with embedded cover art (#316).** The repair failed on every file with a PNG or JPEG cover. An MP4 is now repaired and keeps all its covers. In the Docker image, writing scene chapters into an MP4 with a PNG cover failed too, because the bundled ffmpeg couldn't read PNG images; it now can. For other file types, such as MKV, ffmpeg can't keep the cover: writing chapters turned it into an extra video track. Both now refuse such a file and leave it unchanged.
- **In the Docker image, `.m4v` files can be repaired and get scene chapters.** Both always failed, because the bundled ffmpeg had no muxer for `.m4v`. An `.m4v` with HEVC video still can't be rewritten, in Docker or outside it: ffmpeg doesn't write HEVC into that file type. Such a file is left unchanged.
- **The r18.dev import works again (#411).** Cloudflare started to challenge the browser-like User-Agent the import sent, so every import failed with a 403. It now sends the same User-Agent as the rest of Javbuddy. If the download is challenged anyway, Settings > Metadata says it was blocked by Cloudflare.
- **Switching r18.dev off can't lose its dump when the save fails (#428).** Settings → Metadata deleted the imported dump before it saved the setting; it now saves first. If the dump can't be deleted, the page says so, r18.dev stays off and **Delete dump** tries again. An import still running then no longer brings the dump back. Two first-ever saves of the r18.dev settings at the same time no longer create two rows, of which only one was used.
- **Settings saves no longer put older values back (#421).** Changing the apex lead-in and then the tail quickly keeps both, and an error now shows under the field it belongs to. Saving the r18.dev settings on a page opened before or during an import keeps that import's date, summary and error.
- **With PostgreSQL, a page or task no longer fails when something is saved while it loads a list.** An actor's page, a movie's cast, the scene, highlight and apex lists, actor discovery and import, matching casts to actors, the .nfo sync and conflict check, the Jellyfin link sync, the trickplay backfill and the movie cleanup could stop with "The results of a split query could not be correlated" if, say, a movie or actor was added at that moment. SQLite was not affected, and loads its clip lists as fast as before (#413).
- **A cropped cover is no longer lost with the image cache (#419).** For a movie without a local folder, the crop existed only in the cache, so Purge Cache, the size limit or `ImageCache__TtlHours` silently brought the provider's cover back. It is now kept in the object store, under the new `movie-covers/` prefix, and deleted with the movie. In `Thumbnails` and `Disabled` mode its full size (and in `Disabled` its thumbnail) is served from there.
- **Old actor portraits, gallery photos and cropped covers that exist only in the image cache are copied to the object store (#419).** The Image Cache task does it once, on its next run, and Purge Cache and the size limit do it before they delete anything. What was cached is a converted WebP, so the copy's name ends in `.copy.webp`, and a gallery photo's isn't offered as the original.
- **The Purge Cache confirmation says what is deleted and what is kept (#419)**, and the docs now say that Javbuddy's backups don't include the object store (`/objects`), so it has to be copied separately.
- **The restore confirmation says until when a restore can be undone (#308).** Library Maintenance runs daily and deletes stored images over a day old that the restored database doesn't use, which the pre-restore backup may still need.
- **`ImageCache__Mode=Thumbnails` no longer converts an actor's portrait from the library on every view (#419).** The cached thumbnail is kept while it is current, and the full-size copy that mode doesn't store is no longer made first and then deleted.
- **A failed actor photo upload is logged (#419)**, with the actor's id, the number of photos and the error, but not the file names. The page only said that an image could not be processed.
- **`ImageCache__Mode=Thumbnails` no longer converts every poster, fanart and extrafanart again on each Image Cache run (#308).** A cached thumbnail that is still current is kept, and the full-size copy that mode doesn't store is no longer made first and then deleted.
- **A `poster.jfif`, `folder.jfif` or `fanart.jfif` in a movie's folder is shown (#308).** The library scan already counted it as the movie's artwork, but the image cache didn't look for it.
- **More lists of tag, actor and studio names sort the same whatever the server's language (#308):** tags by number of movies, the tags of highlights and apexes (and so the titles of untitled ones), the tag and actor merge dialogs, an actor's aliases, the Actor Photos page's actor sort and actor list, and the studio filter on an actor's pages. Like the tag list, they now ignore case and otherwise go by character code, so a name starting with an accented letter comes after Z, and Japanese names can change places. The Actors page still sorts names by the server's language.
- **A Library Rescan no longer fails when a movie is deleted while it removes leftover version rows (#308).** An Image Cache run cancelled while it deletes unused files now ends as cancelled, not as finished.
- **Importing an actor portrait or extrafanart from a URL works when the server sends the image as `binary/octet-stream` (#308).** As before, only a file that really is a JPEG, PNG or WebP image is stored.
- Cropping a landscape `poster.jpg` in the library no longer leaves a `poster.jpg.tmp` behind in the movie's folder when the cropped copy can't replace the poster, and neither does a cover crop that is cancelled while it's being saved.
- **VR part detection no longer fails on full-width digits or very long numbers in file names (#301).** A part named with `１`, `２` or a hash-like run of 20 or more digits stopped the detection with an error; such parts are now put in number order like any other.
- **A cover that can't be downloaded no longer holds up every page that shows it (#301).** A wanted or untracked movie's cover whose host is down or answers with an error was downloaded again, for up to 30 seconds, on each request. It is now left alone for 10 minutes after a failure.
- **Restoring a backup into PostgreSQL needs far less memory (#301).** The check for references to missing rows, made before anything is written, held every key and reference of every table as text; it now holds only the numeric keys still needed. It refuses the same backups with the same messages.
- **The player no longer loses a key pressed just as it goes fullscreen, and a clip played from its end no longer closes (#250).** N, P or Esc pressed in the moment between the video filling the screen and the player noticing went nowhere. A clip paused at its end and played again could close the player, or move on to the next clip, instead of starting over.
- **Importing a backup no longer blocks other backups while the file uploads (#301).**
- **A SQLite restore that fails or is interrupted while swapping the database in keeps the current one whole (#301).** Its write-ahead log used to be deleted before the backup was moved into place, so if that move failed the latest changes were lost. The database and its log are now moved aside together and put back if anything fails, at the next start if Javbuddy was killed in between.
- **An error while reporting ffmpeg progress can no longer hang the ffmpeg run (#301).**
- **Cleanup's Delete can only delete the movie its dialog names (#303).** A second click on Delete before the button was greyed out, or the queue reloading under the open dialog, could delete the next movie's folder. A delete that fails with an error now also closes the dialog, which covered the reason.
- **Stopping the container no longer cuts off work in progress (#308).** `docker-compose.yml` now sets `stop_grace_period: 35s`, as Javbuddy can take 30 seconds to shut down and Docker kills it after 10. Add the line to your own compose file.
- **MCP: `grab_release` without a `releaseId` points at `search_releases` rather than a REST route (#308).**
- **Two changes to a movie at the same time no longer overwrite each other (#302).** When a save finds that the movie was changed since it was read (another tab, the API or an MCP client, a rescan, a .nfo sync), it keeps both changes if they touch different fields, and works a cast or tag change out again from the movie as it is now. Edit Metadata saves only the fields you changed, so it no longer undoes what a rescan filled in while it was open; if a field you changed was changed elsewhere too, it saves nothing and names the field. That includes the content type and VR format of each version (#420). Background tasks redo or skip just the movie that changed and carry on.
- **Edit Metadata keeps your input when a field was changed elsewhere (#428).** Instead of telling you to reload the movie, which lost what you had entered, it lists the fields you both changed with their newer values. Enter a newer value to keep it, or choose **Replace with my edits** to save over the ones listed; one that changed again since is refused again.
- **Editing a movie version saves everything or nothing (#420).** Edit Metadata saved the movie's fields first and then each version's content type and VR format, and `PATCH /movies/{id}/files/{fileId}` (MCP: `set_movie_version`) saved the content type, the VR format and primary one by one, so a failure in between left part of the edit applied. Each is one save now.
- **Adding a tag, actor, alias or movie that something else adds at the same moment no longer fails with a database error (#302).** You get the usual "already exists" message, or, for a movie, the one already added. Two unidentified performers added at once each get their own number.
- **Regrouping apexes can't undo an apex edit made at the same time, and deleting an apex no longer deadlocks with the background refresh of clip actors on PostgreSQL (#302).**
- **The minnano-av.com request delay applies to the whole app (#302).** Each tab, API request and background enrichment kept its own delay, so together they could hit the site faster than you set and get blocked.
- **A page full of posters no longer walks the library folders many times at once (#302).** When the 30-second folder listing expires, one walk per library root now serves everything waiting for it, in the background, instead of one walk per poster on a network share.
- **Accessibility basics (#307).** The poster on Movie Detail opens the large view from the keyboard too (it is a button with a visible focus ring). The Torrent Sort file checkboxes and match-code field, the Actors name filter and the Tags page's search and sort controls have names a screen reader can read, the Torrent Sort step headings no longer skip from level 1 to 4 and 5, and Movie Cleanup's Queue order is disabled, like the other controls, while an action runs.
- **DeoVR requests sent as POST answer 404 when there is nothing to serve (#305).** With the integration off, or for a movie that does not exist, a POST to `/deovr` or `/deovr/movies/{id}` answered 400 (a failed antiforgery check while building the not-found page). Missing DeoVR resources now answer a bare 404.
- **"Open in Jellyfin" no longer opens a different movie with a similar code (#298).** Jellyfin's search for `ABP-123` also returns `ABP-1234`, and the first result was linked. A result is now linked only when its file path, name or original title has the movie's code as a whole; this also applies when adding or rescanning a movie.
- **Movie links to Jellyfin made by 0.16.1 or earlier are removed once and looked up again (#424).** They may open a different movie with a similar code. The first **Jellyfin Link Sync** after upgrading that reaches Jellyfin removes all these "Open in Jellyfin" links and then looks up the movies you have again, so links are missing until that sync has got to them. A few may not come back, because Jellyfin's search by code doesn't find every movie; one it doesn't find is tried again later, less and less often. Wanted movies lose their link too, and get one again only once they have a file or when you use **Rescan** on them. Until that sync, or while Jellyfin is off or unreachable, the old links stay. Restoring a backup made by 0.16.1 or earlier does the same again for the links in it. Nothing else about your movies changes, and actors keep their links.
- **Rescan removes a wrong "Open in Jellyfin" link (#424).** A link that 0.16.1 or earlier made to a movie with a similar code (`ABP-1234` for `ABP-123`) used to stay when Jellyfin had no match for the right one. Rescan now checks the linked item itself and removes the link, and says so, when the item is another movie or no longer exists in Jellyfin. If Jellyfin can't be reached, is scanning its library or gives no clear answer, the link stays.
- **Jellyfin Link Sync no longer looks everything up again every 6 hours (#298).** It now looks up only movies you have, not wanted ones, and a movie or actor Jellyfin doesn't have is tried again after one interval, then after twice as long each time, up to 7 days. It looks sooner when a movie's file comes back or the movie is rescanned, and when an actor is renamed, gets a kanji name or an alias, or has a movie newly linked. It also stops after three failed actor lookups in a row, as it already did for movies.
- **The Image Cache task no longer deletes images made while it runs (#300).** A poster converted, or a scene preview being encoded, while the task's cleanup ran could be deleted as unreferenced, leaving a broken preview until it was made again. An actor added during the run could even lose their portrait and gallery photos, originals included. The cleanup now leaves anything written during the run or in the hour before it, looks up actors again before removing their images, and reads the image tables in batches instead of loading them whole, which took a lot of memory on a large library.
- **Image requests no longer wait for a full image cache to be cleaned (#300).** With `ImageCache__MaxSizeMb` set, the request that crossed the limit used to walk the whole cache and delete from it before answering. That now happens in the background, so the cache can go over the limit for a moment, and it removes the images not shown for the longest time rather than the ones made first. The database upgrade adds an index for it.
- **Exporting a clip can no longer fill the image cache volume (#300).** An export checks first that the clip, with 512 MB to spare, fits, and fails with a message when it doesn't; clips are cut one at a time. The free-space checks before a VR part merge and a video repair now also measure the volume the file is on, not the container's root file system.
- **A cancelled scene, highlight or apex preview no longer leaves its half-written file in the image cache (#300).**
- **A failed or truncated r18.dev import no longer replaces the good catalog (#299).** The import now fails, and the imported dump stays, when the download is cut off, holds no movies (an error page, or a changed dump format) or holds less than half as many movies as the imported one; if a much smaller dump is what you want, delete the dump first. Gzip is recognized by content rather than by the URL ending in `.gz`.
- **A failed r18.dev import keeps "Last imported" and the dump date (#299).** It used to stamp the failure with the current time and clear the dump date. Settings > Metadata now shows the failure on its own line.
- **A stalled r18.dev download no longer blocks every scheduled task (#299).** The import gives up after 2 minutes without data, instead of holding up backups, the qBittorrent sync and library rescans until a restart. It also reports progress every 10,000 rows rather than every row.
- **The weekly database vacuum no longer collides with other background work (#296).** With SQLite, the vacuum blocks every other write while it runs, so on a large database a library rescan, image cache run, backup or batch job running at the same time could fail with "database is locked". It now waits until no background work is running (System → Tasks shows it waiting), and background work that starts during the vacuum waits for it to finish. Edits you make in the UI during the vacuum can still have to wait for it.
- **Daily tasks no longer all start at once on a new install (#296).** The first runs of tasks that have never run are now 30 minutes apart, instead of Library Rescan, Image Cache, Trickplay Backfill and Library Maintenance starting in the same minute a day after the first start.
- **Turning on r18.dev, movie discovery or automatic backups takes effect within a day (#296).** While one is off its task only notes that, but that counted as a run, so after turning it on the first import, scan or (with a weekly frequency) backup could be up to 7 days away. The Movie Discovery Scan description no longer says it only scans S1.
- **`/healthz/ready` answers within about 3 seconds when the database can't be reached (#296).** With an unreachable PostgreSQL server it used to wait up to 15 seconds, longer than most probes do, before answering 503.
- **A second grab of a movie no longer takes over the first grab's torrent (#297).** The new download is matched to the newest torrent with the movie's tag that no other download tracks. A grab whose torrent never shows up in qBittorrent leaves the queue (and the sidebar count) after an hour and is listed as Error in Activity > History.
- **A failed VR merge is logged and shown in the sort wizard (#297).** An unexpected error used to leave the Merge step without a message and nothing in the server log.
- **Two Javbuddy instances on one host no longer lose each other's uploaded gallery photos (#359).** Gallery uploads were staged in one fixed folder under the system temp directory, which every instance emptied when it started, so starting a second instance while the first was adding actor photos could save a photo without its original: it then showed no image, and setting it as the portrait failed with "The photo's image file is missing". Each instance now stages in a temp folder of its own.
- **Scheduled tasks cut off by a restart are no longer counted as done (#272).** A run interrupted by the app stopping (a graceful shutdown or a crash) used to count as the task's last run, so a container restarted nightly could keep deferring Library Rescan, Image Cache and the other daily or weekly tasks a full interval at a time, and they never finished. A task is now due one interval after its last *successful* run: an interrupted run is retried as soon as the app is back (if that retry is interrupted too, say the task takes the app down with it, the next one waits an hour like a failure rather than rerunning after every restart), a failed one after an hour (or its interval, when that's shorter), and a run cancelled from System → Tasks still waits a full interval. A run that never got going (its history row couldn't be written, say with the database busy) no longer counts at all. A task that has never run is first due one interval after Javbuddy first saw it, which is now stored, rather than after each start, so weekly tasks on a fresh install no longer need a week of uninterrupted uptime. System → Tasks shows how the last run ended when it didn't succeed (Interrupted, Failed, Cancelled), and `/api/v1/system/tasks` (and the MCP `list_tasks` tool) add an `outcome` to each run and a `lastOutcome` to each task (`succeeded`, `failed`, `cancelled`, `interrupted`); `status` is unchanged.
- **A Base or External URL without `http://` or `https://` is rejected on save (#287).** `192.168.1.5:9696` or `localhost:9696` used to be stored and then crash the Test connection button (ending the page's session) or report "Unexpected response". Settings › Connections now shows an inline error and doesn't save, and any client that still meets such a URL reports "Invalid base URL for X".
- **Settings › Metadata no longer saves the `MinnanoAv__UseChallengeSolver` override as your setting (#287).** The checkbox shows the environment's value, but saving the minnano-av.com settings (or "Enrich all actors now") wrote it to the database, so removing the variable later kept the environment's choice instead of yours.
- **One failed action or refresh no longer ends the page's connection (#288).** A transient error (a locked SQLite database, a network share or qBittorrent briefly unreachable) during an action such as Snooze or Delete in Review/Cleanup, a tag action, a save on Settings or a toolbar action on Movie Detail used to drop the whole tab to "An unhandled error has occurred" and lose unsaved page state. These actions now show the error in the page (it is also logged) and can be retried. The video player, the scene editor and the poster grids are each wrapped so a failure inside them shows a small notice with a **Try again** button instead of taking down the page, and a page that fails while loading shows a reload notice. Live refreshes (Activity Queue progress, Library Import and System > Tasks while a run is in flight, refreshes after a change made in another tab) keep going after a failed attempt instead of silently stopping, and one failing listener of a change notification no longer stops the others or the background job that raised it. On System > Status, a section that fails to load shows its error instead of spinning forever, and broken browser scripts (lazy image loading, infinite scroll, hover playback) are now logged instead of silently ignored.
- **The Movies grid and `/api/v1/movies` no longer repeat or skip movies when paging a sort with ties (#260).** Sorting by status, size, release date, runtime or added left movies with equal keys in no fixed order, so on PostgreSQL neighboring windows could disagree and a movie appeared twice or not at all. Every Movies sort now ends in the movie id, and the Tags list (name, usage, newest) does too.
- **A hung ffprobe or short ffmpeg run no longer stalls media work until restart (#273).** An ffprobe run now times out after 1 minute, a still or hover preview after 2 minutes, and a highlight's trickplay after 2 minutes plus 8 seconds per second of the highlight: the process tree is killed, the gate slot is released, the timeout is logged as a warning with the file path, and the run counts as failed (reason `timeout`) rather than cancelled, so the queues skip that item like any other failed one. Long full-file runs (a movie's trickplay, scene detection, clip export, VR merge, repair) still have no time limit.
- **Torrent Sort no longer offers to delete a torrent's files before the video is confirmed in your library (#262).** Organize and preview now ask javinizer-go for operation mode `organize` (move, no links) explicitly instead of using whatever default mode it is configured with, so an in-place, metadata-artwork or link setup can't leave the only copy of the video in the torrent folder. The Done step's "Delete via qBittorrent" button only appears once the torrent is marked sorted and every file of the torrent that isn't a small extra (a sample, cover or subtitle) has a same-size copy in the movie's library folder that isn't a symlink, so an older copy already in the library (javinizer-go skips the new download as a duplicate) or a link into the torrent's files no longer counts; otherwise it explains why, with a **Check again** button. The same check is enforced when the preview or the delete is requested, so it can't be bypassed from the UI.
- **API: a request the API can't even read now gets the documented field-level 400 (#279).** A malformed JSON body, an enum name the contract doesn't have (`{"status":"owned"}`) or a parameter that isn't a number (`?take=abc`) failed before the route ran, and came back as a bare 400 ProblemDetails with no `errors` (or, in Development, the developer exception page). It is now a ValidationProblem whose `errors` names the field (`status`, `movieIds[1]`, `take`; `""` for a body that isn't JSON at all). A body sent with a non-JSON content type is a 415 ProblemDetails. Pages and media routes answer a bad request as before.
- **Following "Edit in movie" from an open clip player no longer leaves dead keyboard handlers behind (#274).** The clip player's controls, the VR viewer, the scene editor's top-block observer and the Movie Detail scenes timeline looked up their browser-side state by element, which can't be resolved once the page has navigated away, so their teardown found nothing. The old player's Space/F/N/P handlers then stayed on the window for the life of the tab: Space stopped scrolling pages and the F (fullscreen) shortcut stopped working in the next player. A VR clip also kept a 60 fps render loop and its WebGL context running. They are now keyed per instance, and the VR render loop stops by itself if its canvas leaves the page.
- **Saving in the Torrent Sort editor, or organizing, no longer blanks fields javinizer-go returns that Javbuddy doesn't show.** javinizer-go rebuilds the whole movie from the edit it receives, and Javbuddy dropped the members it didn't know (translations, original file name, original cropped-poster URL, manual actress order, the crop's source fingerprint, genre ids and so on), and the sort editor also dropped the source name and URL, so the organized .nfo and file names could lose them. Unknown members now go back exactly as they arrived (#267).
- **Javbuddy now refuses to start on a database migrated by a newer version, instead of running against a schema it doesn't know (#259).** After rolling an image tag back (or pinning an older tag once `:latest` had moved on), an older build used to start anyway, and could then fail on saves or write partial data. It now logs `The database was made by a newer version of Javbuddy than this one`, naming the migrations it doesn't know, and exits without touching the database; restoring a backup made by a newer version was already refused the same way. The Getting Started guide's "Updating" section is now "Upgrading": read the CHANGELOG's Breaking entries, back up first, upgrades are one-way, and how to restore a backup by hand when Javbuddy won't start.
- **`QBittorrent__Category` is no longer ignored once the qBittorrent connection is saved on Settings.** With the URL and API key saved in the UI and the category set by environment variable, grabs and the Queue/History/sync used the saved category (often none) while the Category field showed locked. The environment category now wins, and the locked field shows it; Save keeps the row's own saved category rather than copying the environment value into it (#270).
- **The Jellyfin "Enable" checkbox on Settings is no longer greyed out and stuck on when you set no environment variable.** The shipped `appsettings.json` carried `Jellyfin:Enabled: true`, which counts as an environment override, so the saved setting was never read. It, and the other empty placeholder values for optional integration keys (Javinizer, Prowlarr, Jellyfin, qBittorrent, local library roots, data protection keys path, r18.dev dump source), are removed; a test now guards against any coming back (#269).
- **A backup of a SQLite database no longer occasionally fails with "database is locked".** The snapshot used SQLite's online backup API on connections without a busy timeout, so if the live database refused a reader for a moment (the app committing, or the write-ahead log being checkpointed as a connection closed) the backup failed at once instead of waiting. Both ends of the snapshot now wait up to 5 seconds, like the app's own connections.
- **Library Rescan no longer flips a movie back to Missing right after it was organized.** The rescan lists the library folders first and can spend minutes importing before it checks which movies lost their folder, so a movie the Torrent Sort organized (or you rescanned) in that window looked deleted and lost its file info until the next run. It now looks each candidate's folder up again before reverting it. It also no longer loads every Got movie in full to do that check (#289).
- **Renaming, merging or deleting a tag carried by more than about 32,000 movies no longer fails on SQLite.** Lists of ids in a query were sent as one parameter each, and SQLite allows at most 32,766; they now go as a single parameter, as PostgreSQL already did (#289).
- **The movie list no longer goes dead on opening in a large library.** With a few thousand studios and genres, or long Japanese titles and casts, the page showed the grid but nothing on it responded (filters, scrolling, clicks), with no error on screen: the data it handed over on opening was too big for the live connection, which then closed. Studios and genres now load once the page is live, and the rest is sent compressed, so it stays far below that limit, however many studios and genres the library has. Working out the genre filter's choices is also much quicker on PostgreSQL (about 6 ms instead of 350 ms with 2,000 genres across 30,000 movies), which makes the movie list open about a third of a second sooner there.
- **Pages no longer flash a "Loading…" line after you open them, which was most visible on PostgreSQL.** A page arrived complete from the server, then its live version started empty and loaded everything again, showing "Loading…" until it had. The actor page, its Missing and Edit pages, a movie's page, Activity > Queue and History, System > Status, Tasks and Backups, and Settings > Connections, Metadata and DeoVR now keep what they showed on screen from the start (a movie's page with its cast, tags and clips). The movie list, Missing, Scenes, Tags, Review, Discover and actor photo pages, Activity > Torrents, System > Statistics, the torrent sort wizard, the connection settings panels and the actor merge, tag merge, actor .nfo sync and "Write Javbuddy metadata to .nfo" dialogs show their layout at once. Sections that are still loading show shimmering placeholders the size of their content instead of "Loading…", a count of 0 or "no photos yet".
- **Javbuddy now refuses to start when the image cache folder holds your durable data, and cache cleanup only deletes the cache's own files.** The daily Image Cache run and Purge Cache (System > Status) used to delete every unreferenced `.webp`, `.webm` and `.jpg` anywhere under `ImageCache__Path`. If that path pointed at a folder that also held the object store, as in `ImageCache__Path=/data` with `ObjectStore__Path=/data/objects`, they deleted every uploaded actor photo and generated trickplay sheet. Now the app won't start when the object store, data directory, backup folder or the app's own folder is inside the image cache folder or is that folder, and the error names both paths. Cache cleanup now only touches files the cache writes itself: files in its two-character shard folders that are named after a cache ID. Anything else under the cache folder is left alone.
- **The movie page's .nfo editor no longer silently undoes newer changes to the .nfo.** Reopening the editor showed the file as it was when you first opened it on that visit, and saving wrote that text back over anything changed since, such as an actor name sync, a "Write Javbuddy metadata to .nfo" push, an API sync or Jellyfin. The editor now reads the file each time it opens, and Save refuses to write if the file changed after you opened it, saying so and keeping your edits in the editor, as resolving an .nfo conflict already did.
- **Restoring an earlier .nfo version no longer overwrites newer changes to the file (#318).** The movie page's .nfo editor, History > **Restore this version**, now refuses to write if the .nfo changed after you opened the editor (an actor name sync, an API sync, Jellyfin, another tab), as Save already did, and tells you to reopen the editor. It also says so when the version has dropped out of the history meanwhile. A change made while the save itself is running is kept too, also when resolving an .nfo conflict. If the replaced text can't be stored in the history, Save and Restore now put the file back as it was and say so. Edit .nfo on a file Javbuddy isn't allowed to read no longer breaks the page.
- **Repairing broken B-frames or writing scene chapters into a video no longer replaces it with a shorter or incomplete copy.** Both rewrite the file with ffmpeg, and the original was deleted as soon as the new copy had any length at all, so a copy that stopped early or lost an audio or subtitle track replaced your only copy. The new file must now be as long as the original (within 1 second, or 0.5% for files over about 3 minutes) and have the same number of video, audio and subtitle streams; otherwise the job fails with the reason and the original is kept. A file that can't be probed, or that doesn't record its duration (for example a Matroska recording that was interrupted), is left unchanged.
- **Deleting a movie with its files no longer deletes another movie's folder (#284).** The folder lookup is forgiving (it matches a code inside a longer name, or a different zero-padding), so deleting a Missing `ABC-1` with "delete files" could remove the folder of a tracked `ABC-001`, and a folder named `ABC-123 + ABC-124` went with either movie. Movie Detail, Cleanup and `DELETE /api/v1/movies/{id}?deleteFiles=true` now refuse, keeping the folder and the movie, unless the folder's name is the movie's code and no other tracked movie names it or resolves to it (a folder named exactly `ABC-001` still goes with `ABC-001`, even when a tracked `ABC-1` only reaches it through zero-padding). A movie folder that is itself a symlink is refused, and the file list shown before deleting no longer includes files inside a symlinked subfolder, which the delete leaves alone (it removes only the link).
- **Two saves of the same movie's .nfo at once can no longer leave a cut-off or mixed .nfo (#284).** Every .nfo write went through the same `<name>.nfo.tmp` file, so a drift push, an API sync, an actor sync or a conflict resolved in another tab could swap in the other writer's half-written file, and report the wrong outcome. Each write now uses its own temp file, flushed to disk before it replaces the .nfo, and writes to one .nfo take turns, so a conflict check and the save that follows it can't be interleaved with another write.
- **A poster, fanart or actor image that is re-converted while it's being shown no longer comes out cut off or garbled (#284).** Re-converting an image (its source or crop changed) rewrote the cached file in place, so a page or a browser range request reading it at that moment could get a truncated or mixed image, and the browser could keep it. The new file is now written next to it and swapped in with one rename.
- **Repairing a video or writing its scene chapters no longer deletes a `<video>.bak` file you made yourself (#284).** While swapping in the rewritten file, Javbuddy parked the original as `<video>.bak` and first deleted any file already there. The original is now parked under a name of its own (`<video>.javbuddy-<id>.bak`), so nothing that was already in the folder is touched.
- **A cancelled or failed VR part merge no longer leaves a half-written `.merging.mp4` behind that the library counts as a second version of the movie (#284).** The partial file was removed only when ffmpeg reported a failure; cancelling the merge, or an error from ffmpeg or the check that follows, left it in the folder. It is now removed however the merge ends, and library scans skip merge leftovers (including the `<folder>.merging.mp4` older versions left) as they already skipped repair leftovers.
- **Stopping Javbuddy during a video repair, chapter write or VR part merge no longer risks leaving a movie missing (#284).** These jobs weren't tied to shutdown, so a `docker stop` ended the process mid-rewrite: ffmpeg wasn't stopped, the original wasn't put back, and if the stop landed at the wrong moment the movie existed only as a backup file no scan recognises, so it looked deleted. They now run as application jobs that shutdown cancels and waits for (ffmpeg is stopped and the original restored), each with its own services rather than the browser tab's that started it. Javbuddy also records each rewrite's temporary files in its data folder (`file-operations/`) before creating them, so if the process is killed anyway, the next start puts a parked original back and deletes the leftover temporary files. It acts only on those recorded files, deletes a parked original only when the rewritten file in its place is provably the finished, verified one, and leaves everything alone (trying again on a later start) while the movie's folder can't be reached, for example on an unmounted share.
- **The configuration reference lists every setting and its examples work (#286).** It now covers the Trickplay, New movie artwork and Apex playback settings, `LocalLibrary__RootPaths` as a single JSON, comma or newline value, `TZ` and `ASPNETCORE_HTTP_PORTS`, and the `/metrics` and `/healthz/*` endpoints, and lists every route that needs no key. The `ImageCache__QualityThumb` default is `85`, not `75`. The Compose and Kubernetes examples used a nonexistent image name and a read-only library mounted over `/data`; Compose now points at the working example in Getting started, and the Kubernetes one uses the published image, `fsGroup` and health probes. `run_task` is documented as able to write generated artwork into movie folders. The README's task list, the architecture doc's project count and the `.nfo` parser names in the local library format doc are corrected.
- **The page is less likely to show the reconnect notice while the server is busy (#294).** The server's keep-alive ping had been slowed from every 15 to every 20 seconds, while the browser still gives up after 30 seconds without hearing from it, so a single ping delayed by a busy moment (a long library scan) could drop the connection. It's back to every 15 seconds.
- **Opening another movie or actor quickly no longer mixes the two pages (#295).** Going from one movie (or actor) straight to another while the first was still loading could show the first one's scenes, cast, movies or photos on the second one's page. A load that has been overtaken is now dropped.
- **Actor import scans, actor imports and Discover's "Scan Now" keep running when you leave the page (#295).** Navigating away, a refresh or a dropped connection used to cancel them part-way, which left an actor import half done. They now run in the background with their progress in the sidebar, and coming back shows the running job or its result; Cancel still stops them. The candidates found and the list of imported actors are kept until the next scan or a restart.
- **Settings › Metadata asks before it deletes the r18.dev dump (#295).** "Delete dump" deleted the imported catalog on one click and also saved whatever else was changed in the drawer; it now asks first and leaves unsaved edits unsaved. Switching the source off, which deletes the dump too, says so before it saves.
- **Actor pages no longer load the photo gallery twice (#295).** The list read for the first display is handed to the live page, up to about 240 photos; a larger gallery is still read again.
- **Jumping far down a long poster grid stays where you jumped to (#363).** After dragging the scrollbar or a similar jump, the browser could move the page on by hundreds to thousands of pixels as the cards there loaded.
- **API: adding photos answers exactly the photos that request added (#293).** The response was worked out by comparing the gallery before and after, so photos added by someone else at the same moment could be listed too.
- **PostgreSQL: a save no longer fails with a deadlock while the stored clip actors refresh in the background (#365).** The refresh locks up to 100 movies at a time in no fixed order, so editing several movies, deleting or merging an actor, or **Apply Rules to Library** at the same moment could each end up waiting for the other, and PostgreSQL then aborted one of them, sometimes yours. The refresh and the tag-rule passes now take movies in the same order as every other save, and a write PostgreSQL still aborts for a deadlock is run again instead of failing. SQLite was never affected.
- **After a restore, a new clip can no longer show a deleted clip's picture for a while (#308).** On PostgreSQL a restored database gave the ids of deleted rows out again, and images are looked up by id. Restoring a backup made on SQLite, or one made on PostgreSQL from this version on, now keeps those ids used; an older PostgreSQL backup restores as before.
- **The weekly database maintenance no longer times out on a large PostgreSQL database (#308).** It had to finish within 30 seconds. Each step of a restore into PostgreSQL, the final commit included, now gets 10 minutes instead of those 30 seconds too.
- **VR 2D in the full-window player has one set of controls, and its projection picker can be reached (#460).** The browser's play, time and volume controls were drawn under Javbuddy's scrub bar, and the title covered the picker. The scrub bar now has the play, time and volume controls in VR 2D too, there and in Review and Cleanup, and the picker sits below the title. Turning VR 2D off no longer leaves a play button that does nothing, a double-click leaves fullscreen again, and a clip in VR 2D keeps its controls in fullscreen when you press F. In Review and Cleanup, the bar's play, clock, mute and fullscreen controls are now readable in the light theme; they were light grey on a near-white card.
- **Grabbing a torrent qBittorrent already has says so (#308).** It used to show only "qBittorrent returned 409".
- **The disk space checks before an upgrade's backup or a database vacuum measure the right volume (#308).** With a volume mounted at `/data`, a folder such as `/database` was counted as part of it.
- **A bulk .nfo push started while Javbuddy shuts down ends as failed instead of staying "running" (#308).**
- **A malformed page from minnano-av.com or a studio site can no longer tie up a CPU core, nor an oversized one the memory (#308).** Matching a pattern in a page gives up after 5 seconds, and a page over 5 MB is refused.
- **Searching the tag tree and ignoring or merging tags disregard upper and lower case in every system language (#308).** With a Turkish locale, `BIKINI` didn't find `bikini`.
- **Labels, a filter name and heading levels for screen readers** in Settings › Connections and the torrent sort wizard (#308).
- **The "queued" message on System › Tasks goes away** after a few seconds (#308).
- **A video repair finishing late no longer shows its result** in another movie's repair dialog (#308).
- **A double click on Snooze or Blacklist in Movie Cleanup** no longer acts on the next movie too (#308).
- **A studio, genre or other filter clicked in one tab can no longer be applied in another (#308).** With two tabs or devices opening the Movies page at about the same time, the wrong one could take the filter.
- **System → Statistics loads faster, above all on PostgreSQL, and its top tags show a subtag with its parent (#416).** A subtag reads "Hair › Long", as on other pages, and a long name wraps instead of being cut off. Tags, actors, video codecs or library roots with the same number of movies now keep the same order each time.
- **A save during database maintenance says so instead of "database is locked" (#422).** While the SQLite database is being vacuumed, which takes minutes on a large file, a save waits up to 30 seconds and then says that maintenance is running and to try again. The API answers 503 with a `Retry-After` header instead of a 500, and MCP tools say the same. Nothing is saved in that case; adding an actor, editing a clip and similar forms keep what you typed, where some pages used to stop responding. Actions that also change something outside the database (deleting a movie with its files, changing its images or `.nfo`, organizing a download, sending a torrent to qBittorrent or removing it there) are refused up front, before anything is changed.
- **Temporary files left by a crash are removed without a restart (#422).** The cleanup at startup skips files less than an hour old, so those stayed until a later start. The daily Library Maintenance task now removes them once they're a week old. Both cleanups only delete the names Javbuddy gives its own temporary files; the one at startup used to delete anything in the temp folder whose name began with `javbuddy-`, even a backup you had saved there.
- **An actor's Missing page no longer counts wanted movies as "In Library".** Movies you track but don't own yet were counted and filtered with the ones you own, while "Missing" held only the releases you don't track. The summary and the buttons now say Untracked, Wanted and Got, as the Movies page's **All releases (r18.dev)** view does. In both places, and in the other lists of r18.dev releases, a wanted movie is now marked "Wanted" instead of "Missing".

### Security

- **Breaking (Docker): Javbuddy can no longer change its own program files in the image (#308).** `/app` now belongs to root and is read-only for the container's user, whichever `user:` you set (except root). Nothing changes for you if your storage paths are the image's own (`/data`, `/cache`, `/objects`) or on volumes. If `ConnectionStrings__Default` (its SQLite file), `Data__Path` (with Postgres), `Backup__Path`, `DataProtection__KeysPath`, `ImageCache__Path` or `ObjectStore__Path` is relative or under `/app` without a writable volume there, Javbuddy now refuses to start and names the setting; remove it or set an absolute path on a volume. The same goes for an empty value, except for `Backup__Path` and `DataProtection__KeysPath`. Files stored that way are only in the old container and are deleted with it, also when `docker compose up` replaces it. So before you update, stop it and copy them out, e.g. `docker stop javbuddy`, then `docker cp javbuddy:/app/. ./old-app`.
- **The link of a grabbed release is no longer saved, and the links already saved are removed (#308).** A Prowlarr download link can contain Prowlarr's API key, and nothing used the saved copy; the downloads themselves stay in the queue and history. Copies can remain in these places:
  - Backups made before this update, and the pre-upgrade backup this update makes of a SQLite database. Delete them once you no longer need them.
  - On SQLite, the free pages of the database file, where this update leaves the old rows, links included, until something else is stored there. Every new backup copies them too. **Compact database** on System → Tasks clears them (#422); the weekly Database Maintenance only does so when at least 10% of the file is free.
  - On PostgreSQL, the server's own data files, until someone runs `VACUUM FULL "TorrentDownloads"` on the database, which Javbuddy never does. New Javbuddy backups, the pre-upgrade one included, don't contain the links.

  Regenerating the API key in Prowlarr makes every remaining copy of the key useless; do that if you ever shared a backup.
- **Fetching a release's download link is no longer written to the log or to traces (#308).** The Prowlarr API key was already masked there, but a private tracker's address that Prowlarr redirects to was recorded with a passkey in its path. A failed grab still says why.
- **Images with an extreme number of pixels are refused before they are decoded (#301).** A small file can declare an image that takes gigabytes of memory to decode, enough to get Javbuddy killed. An image over 120 megapixels, or one over 64 megapixels in a format that only decodes at full size (PNG, GIF), is no longer converted, and uploading one says why. Large JPEG photos, 8K posters and 600 dpi scans stay within the limits.
- **A VR merge refuses parts whose file or folder name contains a line break or another control character (#301).** Such a name could add its own instructions to the list of files ffmpeg merges.
- **The release build is locked down and fails on known-vulnerable packages (#304).** CI jobs run with a read-only token unless they need more, every GitHub Action is pinned to a commit, a moderate, high or critical NuGet advisory (transitive packages included) fails the build, and the .NET SDK is pinned to 11.0 by `global.json`: building from source needs an 11.0 SDK.
- **The Docker image is built only with the NuGet package versions recorded in the repository (#425).** CI and the Docker build now fail when the version or content of a package the app uses differs from the committed lock file (`Javbuddy/packages.lock.json`), instead of quietly using another one. Packages that only the tests and benchmarks use are no longer in a lock file. If you build the image from a changed copy of the source, update the lock file first; [CONTRIBUTING.md](CONTRIBUTING.md#package-lock-file) says how.
- **Settings › Connections no longer sends stored or environment API keys to the browser (#287).** The javinizer-go token and the Prowlarr, Jellyfin and qBittorrent keys used to be filled into their (masked) inputs, so they sat in the page and the live DOM for anyone who opened the page, and an env-set key was loaded the same way. Secrets are now write-only: the field starts empty and shows "(saved — leave blank to keep)" for a saved key or "Set via `Prowlarr__ApiKey`" for an environment one. Saving with the field blank keeps the saved key (including one saved meanwhile from another tab), typing a value replaces it, and a new **Clear saved value** link removes it. Test connection still uses the saved or environment key. The rule is in `docs/ui-guidelines.md` for future integrations.

- **MCP: an optional `Mcp__Key` that the JSON API refuses, so `Mcp__AllowDestructive=false` can hold on the server (#261).** `/mcp` and `/api/v1` used to accept the same `Api__Key`, and the `add_actor_photo` tool told the assistant to upload files to `/api/v1` with it, so an assistant that can run shell commands (Claude Code can) could reach everything MCP withholds, including deleting a movie's folder with `DELETE /api/v1/movies/{id}?deleteFiles=true`. Set `Mcp__Key` (environment only, like `Api__Key`) and `/mcp` accepts only that key while `/api/v1` answers it with 401; `/mcp` then refuses `Api__Key`. The MCP server also runs with only `Mcp__Key` set, the JSON API then staying off. Without `Mcp__Key` nothing changes: `/mcp` takes `Api__Key`, and the docs now say plainly that this key opens the whole JSON API. Javbuddy warns at startup when `Mcp__Key` is the same as `Api__Key`. `add_actor_photo` no longer tells the assistant to use its key on the JSON API: it leaves uploading local files to the user (the actor's page, or the JSON API with `Api__Key`). If you connect an assistant, set `Mcp__Key` and give the client that key instead of `Api__Key`; see [MCP server](docs/configuration.md#mcp-server).

## [0.16.1] - 2026-12-20

### Fixed

- **On PostgreSQL, a long title, cast list, download link or error message no longer makes a save fail.** Text columns had length limits that SQLite never enforced, so the app writes scraped and derived text of any length; Postgres refused the whole save over one value past its limit, so a discovery run, a torrent grab through a long Prowlarr link, a library-wide cast sync or a long `.nfo` drift report could fail, and so could restoring a SQLite backup that held such a value (long drift details, download links over 2,000 characters and cast lists over 500 were seen in a real library). Every text column on Postgres is now unbounded `text`; upgrading changes the column types in place, without rewriting any table. A restore that failed for this reason and is still staged goes through after you upgrade and restart.

## [0.16.0] - 2026-12-20

### Added

- **PostgreSQL support.** Javbuddy can now store its data in PostgreSQL 18 or later as well as SQLite (still the default). Set `Database__Provider=Postgres` and `ConnectionStrings__Default`; the schema is created and upgraded at startup like on SQLite, and PgBouncer in transaction mode works. Codes, names and tags still match regardless of case on Postgres (through the `citext` extension, created automatically). Backups are portable: a backup made on either database restores onto either, which is also how you move an existing SQLite library to Postgres. On Postgres the Database Maintenance task runs `VACUUM (ANALYZE)`, and the r18.dev dump and backups are kept under the new `Data__Path` folder (`/data` in the Docker image). See [PostgreSQL](docs/configuration.md#postgresql).

### Changed

- **The Actors page loads faster.** Each actor's movie, owned and photo counts are now worked out in one pass over the library instead of one lookup per actor and count: with 8,000 actors the list loads in about 0.35 s instead of 0.55 s on SQLite, and 0.25 s instead of 1.7 s on PostgreSQL.

## [0.15.0] - 2026-12-20

### Changed

- **Hover previews are now AV1 instead of VP9: about a quarter smaller, slightly sharper, and quicker to make.** Scene, highlight and apex hover previews are encoded with AV1 (SVT-AV1). Compared on 11 clips from six movies (1080p, 4K and 8K VR), they came out 26% smaller at a slightly higher quality (VMAF 96.0 vs 95.7) and were quicker to encode, using about 125 MB more memory while encoding. Existing VP9 previews are re-encoded the next time they're needed (opening the movie, the Scenes wall or hovering a clip); until then, a clip shows its screenshot without the hover video. Previews of sources above 60 fps are capped at 60 fps. Screenshots, trickplay and other WebP images are unchanged.
  - AV1 plays in current Chrome, Edge and Firefox on any device. **Safari only plays it on devices with AV1 hardware decoding** (Macs with an M3 chip or later, iPhone 15 Pro or later), so previews no longer play in Safari on older Macs, iPhones and iPads; use another browser there.
  - Running from source: the `ffmpeg` on the `PATH` (or `Ffmpeg__Path`) now needs the `libsvtav1` encoder, or hover previews fail to generate. The Docker image bundles it (and no longer bundles the VP9 encoder).

### Fixed

- **Going back to an actor with photos from one of their movies no longer jumps the page for a moment.** The page opened where you left it, then briefly showed a spot further up (often the photos) before snapping back, as it finished loading. It now stays put.

## [0.14.4] - 2026-12-20

### Added

- **Javbuddy warns when javinizer-go won't allow a sort destination or download folder (#228).** javinizer-go only scans and organizes inside its `api.security.allowed_directories`, and a folder outside them used to fail only partway through the sort wizard, with "Access denied to requested directory". The Destination step, and a successful javinizer-go connection test in Settings, now name every destination alias, and every path mapping's javinizer-go folder, that isn't inside an allowed directory (or is inside a denied one). For a missing one, an **Add to javinizer-go's allowed directories** button adds that folder to javinizer-go's settings; nothing changes there unless you click it.

### Changed

- **Actor Detail loads much faster for actors with many photos (#166).** The Photos card now renders 300 photos at a time instead of every tile at once (the next 300 load as you scroll once "Show all" is open; an album opened there still shows all its photos), and the photo count, albums and viewer still cover every photo. The Scenes, Highlights and Apexes sections' missing-image checks also run once per visit instead of twice.

### Fixed

- **Sorting a torrent no longer keeps "Organizing…" forever when javinizer-go fails to move a file.** If javinizer-go couldn't organize one or more files, the Organize step kept waiting (up to 45 minutes) and you had to reload the page to see what happened. It now stops as soon as javinizer-go finishes, and shows which files failed and why, with the Retry button. A cancelled organize job, or an error reaching javinizer-go while organizing, is reported the same way.
- **Actor Detail's photos and posters no longer flash empty while the page loads.** Photos and posters already on screen used to blank out and fade back in, sometimes twice, as the page finished loading or when you came back to the actor from one of their movies; they now stay put. Reloading the page while scrolled down also no longer shows the top of the page for a moment before jumping back to where you were (Chrome and Edge), and scrolling right after the page restores your position is no longer held back for a couple of seconds.
- **Going back to an actor from one of their movies opens the page where you left it.** The page used to show the top of the filmography for a moment before jumping down to your place; it now appears already scrolled there, without the small jump that followed while it finished loading.
- **Upgrading from a version before 0.10.0 no longer stalls at startup on a large image cache.** The database upgrade to 0.10.0 removes image cache entries whose movie codes differ only by case, and it compared every entry with every other one: with about 100,000 cached images (a few thousand movies with screenshots), Javbuddy spent several minutes on it before it started answering. It now takes well under a second. Databases already on 0.10.0 or later aren't affected.
- **A missing image no longer costs a whole page render.** When a poster, thumbnail, actor photo, trickplay sheet, or a scene, highlight or apex screenshot that is still being generated wasn't there, Javbuddy answered the image request with its full "page not found" page, built with the sidebar and its database lookups, about 75 KB each. Such requests now get an empty "not found" answer, so a page with many missing images loads lighter. Pages that don't exist still show the "page not found" page.

## [0.14.3] - 2026-12-19

### Fixed

- **The local-photo upload instructions for assistants are more reliable.** `add_actor_photo`'s description now names the `X-Api-Key` header and points to the server's `ImageUpload__MaxBatchFiles` limit instead of a fixed 500, and the example command in the configuration reference stops with a message when no images match and no longer fails under `set -e` when no album is given.

## [0.14.2] - 2026-12-19

This version was only tagged: it has no GitHub release and no `:0.14.2` Docker image. Its change is included in 0.14.3.

### Added

- **An assistant can upload a folder of local images to an actor's photo album.** The MCP server can't read files on the assistant's machine, so `add_actor_photo`'s description now tells the assistant to POST them to the JSON API's multipart route from its own shell, and the configuration reference has a ready-made command for it.

## [0.14.1] - 2026-12-19

### Added

- **The JSON API can delete, merge and ignore movies, actors and tags.** `DELETE /movies/{id}` removes a movie from the library, as Delete on its page does, and lists it under `/history/deleted`; add `?deleteFiles=true` to also delete its library folder, the files `/movies/{id}/delete-preview` lists. `POST /actors/{id}/merge` merges an actor into another one (send `targetActorId`; `updateNfoOnDisk: true` also renames them in their movies' `.nfo` files, as the Merge dialog's option does), and `DELETE /actors/{id}` deletes one. `POST /tags/{id}/ignore` ignores a tag, as the Tags page does, `POST /tags/{id}/merge` merges it into another (`targetTagId`, and `createReplacementRule` to keep metadata mapping it to the target), and `DELETE /tags/{id}` deletes it. `POST /tags/bulk` takes `ignore` and `merge` too, for up to 500 tags. A merge answers with the actor or tag merged into, and a delete or ignore answers 204. An unknown id is a 404, and a change the app refuses, such as merging something into itself or deleting a tag that has subtags, is a 422 with the reason.
- **The JSON API can manage an actor's pictures.** `GET /actors/{id}/photos` lists their photo albums and photos, with links to each image. `POST /actors/{id}/photos` adds photos, either uploaded as `multipart/form-data` (one or more files and an optional `albumId`) or fetched from a URL sent as JSON (`url`, `albumId`). `PATCH /actors/{id}/photos/{photoId}` moves a photo into an album, or out of it with `albumId: null`, and `DELETE` deletes it. `POST /actors/{id}/albums` adds an album, `PATCH /actors/{id}/albums/{albumId}` renames it, and `DELETE` deletes it together with the photos in it, as the gallery does. `PUT /actors/{id}/portrait` sets the portrait from an uploaded file, a URL (`url`) or one of the actor's photos (`photoId`), uncropped, and `DELETE /actors/{id}/portrait` goes back to the picture from the library or metadata. Uploads keep the web UI's size and format limits. A photo or album of another actor is a 404, an album name the actor already has a 409, and a refused upload or a URL that can't be fetched a 422 with the reason.
- **The MCP server can edit actors and tags, and, if you allow it, delete and merge.** New tools edit an actor's profile (only the fields given change), add and remove an actor's aliases, and add, rename or move a tag. `bulk_triage_tags` can now ignore tags as well as approve them; it's now marked destructive, since ignoring deletes the tag from every movie and scene, but stays on by default. With `Mcp__AllowDestructive=true` the assistant can also delete a movie, an actor or a tag, and merge actors or tags. Deleting a movie through MCP always keeps its folder and files, and merging actors never rewrites `.nfo` files: both stay in the JSON API, where a person confirms them.
- **The MCP server can manage an actor's pictures.** New tools list an actor's photos and albums, add a photo from an image URL, add and rename albums, move a photo between albums, and set the portrait from an image URL or one of the actor's photos. Setting the portrait replaces any portrait uploaded before, so it's marked destructive, but it's on by default. With `Mcp__AllowDestructive=true` the assistant can also delete a photo, delete an album with the photos in it, and remove the uploaded portrait.

### Changed

- **The Repair Video dialog's explanation is an info button beside its title.** The paragraph under the title is now an ⓘ that shows it on hover or keyboard focus, and the "~10–30 seconds" estimate is gone from it.

### Fixed

- **A movie reverted to Missing because its folder is gone no longer keeps ghost versions.** A rescan cleared the movie's file details but left its version rows, so it still listed video files that no longer exist. Both the Library Rescan and a single movie's Rescan now remove them, and the next Library Rescan cleans up the ones already left behind.
- **A cover shown from its remote URL is no longer cropped to its middle.** With the default `LocalMovies` image cache mode, the movie page's poster, the search box, Cleanup's summary and the metadata refresh dialog cut out the center of the full jacket scan. They now keep the front cover on the right, as the poster grid already did.
- **The API reference at `/api/docs` works behind an HTTPS reverse proxy.** Its "Test Request" calls went to `http://`, which the browser blocks on an HTTPS page as mixed content. The OpenAPI document now takes the scheme from the proxy's `X-Forwarded-Proto` header, as DeoVR's links already did.

## [0.14.0] - 2026-12-18

### Added

- **A JSON API for scripts and other tools, under `/api/v1`.** It's off until you set an API key in `Api__Key`. Callers then send the key as the `X-Api-Key` header, as `Authorization: Bearer <key>` or as `?apikey=`. It reads the library and makes the everyday changes, and deletes no movie, actor, tag, file or folder: the one thing it can remove is a download, from the queue and qBittorrent, and that keeps the downloaded files. Checking a movie's `.nfo` also records the drift it finds, as a metadata edit does. Lists come a page at a time, and links point at the matching Javbuddy pages and images. An interactive reference with every route is at `/api/docs`, and the OpenAPI document is at `/api/v1/openapi.json`. Only `/api` needs the key: the web UI and the stream and download addresses work as before. See the configuration reference for rotating the key. What it covers:
  - **Javbuddy itself:** `/system/status` (version, migrations, integration health), `/system/tasks` and `/system/tasks/{slug}` (scheduled tasks and their runs) and `/system/diskspace` (each location by name, such as Data, Library or Image Cache, never its path; error text from a task run has any path removed too). `POST /system/tasks/{slug}/run` runs a task now, like Run now on System > Tasks, and answers with the task's address to check on it; a task that's already running answers 409.
  - **Search and codes:** `/search` finds movies and actors. `POST /movies/status` checks up to 500 codes at once, for a browser extension that marks codes on a page: each comes back as got, wanted, downloading, deleted or untracked, with a link to its page in Javbuddy and, for one you have (got), its main file's name, resolution, codec, bitrate and size. Codes match the way they do elsewhere in Javbuddy, ignoring case, hyphens, zero-padding and distributor prefixes, so `118ABP-001` finds `ABP-1`. `/parse` finds the code in a release or file name and says whether you have it. `/movies/lookup` shows a release's details from r18.dev, or else javinizer-go, without adding it.
  - **Movies:** `/movies` and `POST /movies/query` list the library with the Movies page's filters and sorts, and `/movies/options` gives the values those filters offer. `/movies/missing` lists wanted movies by release date. `/movies/{id}` and `/movies/by-code/{code}` give one movie with its tags, cast, versions and Cleanup review state (blacklisted, snoozed until, last reviewed), and `/movies/{id}/files`, `/cast`, `/nfo` (how its `.nfo` differs from Javbuddy's metadata, and the `.nfo` Javbuddy would write) and `/delete-preview` (the files deleting it would remove) give one part each. File names come back without their folders.
  - **Changing movies:** `POST /movies` adds a code as wanted and looks up its metadata, as Add a movie does; a code you already have, however it's written, answers 409 with that movie's id. `PUT /movies/{id}/status` and `/favorite` set Got or Missing and the favorite mark, and setting what's already set changes nothing. `POST /movies/bulk` applies one status, favorite and tag change to up to 500 movies, with a result for each. `PATCH /movies/{id}/metadata` changes only the fields you send (`null` clears one), and `PATCH /movies/{id}/files/{fileId}` makes a version the main one or sets its VR format or content type. The cast and tags change through `/movies/{id}/actors`, `/cast` and `/tags`; the Cleanup flags through `/movies/{id}/review/snooze`, `/blacklist`, `/unblacklist` and `/reviewed`; and `PUT /movies/{id}/broken-bframes` flags a broken video. `POST /movies/{id}/rescan` rescans one movie straight away, as the web UI's Rescan does, so it may crop a landscape `poster.jpg` in the movie's folder into portrait, in place.
  - **Metadata and `.nfo` files:** `POST /movies/{id}/metadata/javinizer/fetch` scrapes a movie with javinizer-go and shows what would change, field by field, without changing anything; `/apply` then takes the fields you pick, for 30 minutes after the fetch. `POST /movies/{id}/nfo/sync` writes Javbuddy's metadata into the movie's `.nfo`, and `POST /nfo/push` does it for many drifting movies in the background, as the Movies page's "Write Javbuddy metadata to .nfo" does.
  - **Scenes, highlights and apexes:** `/movies/{id}/clips` gives a movie's clips with the range each one plays, its tags (its own, passed down to it, or carried by a clip inside it), its actors and where they come from, its favorite mark and its screenshot and preview. `/clips` is the Scenes page across the library, one kind at a time, filtered by actor, tag, movie or favorites, and `/clips/options` lists the tags and actors to filter by.
  - **Actors and tags:** `/actors` lists actors by name, with search and a favorites filter. `/actors/{id}` gives an actor's profile, aliases, measurements and how many of their movies you have, `/actors/{id}/movies` their movies in the library, and `/actors/{id}/missing-releases` their r18.dev releases you don't have, as their Missing page lists them. `/tags` lists tags with how often they're used, a page at a time, and `/tags/tree` nests subtags under their parent.
  - **Changing actors and tags:** `POST /actors` adds an actor by name, and a name another actor already has answers 409 with that actor's id. `PATCH /actors/{id}` changes only the profile fields you send (`null` clears one), keeping the old name as an alias on a rename, as Edit does. `PUT /actors/{id}/favorite` sets the favorite mark. `POST /actors/{id}/refresh` fills in what's missing from the `.nfo` files of the actor's movies, as Refresh does on their page, and says what it found. `POST /actors/{id}/aliases` adds an alias and `DELETE /actors/{id}/aliases/{aliasId}` removes one, by the id `/actors/{id}` lists it with. `POST /tags` adds a tag, optionally under a parent (a name another tag has answers 409), and `PATCH /tags/{id}` renames it or moves it under another tag or back to the top. `POST /tags/{id}/approve` approves a tag waiting for review, and `POST /tags/bulk` approves many at once, counting only the ones that were waiting. Ignoring and merging tags aren't in the API, since both delete the tag from every movie.
  - **r18.dev catalog and discovery:** `/catalog/releases` browses the r18.dev catalog with the Movies page's "All releases" filters, each release marked got, wanted, deleted or untracked (skip up to 5000; narrow the filters to go deeper). `/catalog/releases/{code}` gives one release's details, `/catalog/releases/{code}/related` the rest of its series, and `/catalog/suggest` the codes starting with some text. These need the r18.dev dump and answer 503 while it isn't imported. `/discover` lists the new studio releases waiting on Movies > Discover, newest first, a page at a time and optionally for one studio, with what deciding needs (code, title, studio, release date, actresses, cover); `/discover/{candidateId}` gives one release in full, gallery included, whatever its status. `POST /discover/{candidateId}/add` and `/dismiss` add one to the library or dismiss it, as the page's buttons do.
  - **Releases and downloads:** `/movies/{id}/releases` searches Prowlarr for a movie, as its search button does, with the indexers Prowlarr skipped. Each release has a `releaseId`, and `POST /movies/{id}/grab` sends that release to qBittorrent for 30 minutes after the search; an older or already used id answers 410, so search again (a grab that qBittorrent or the indexer refuses leaves the id usable, and two calls with one id can't both send it). Release and download links never come back, since a Prowlarr link carries its API key. `/queue` lists the downloads in Activity > Queue with qBittorrent's live progress, speed and time left, `/queue/status` counts them by status, and `POST /queue/refresh` syncs with qBittorrent now. `DELETE /queue/{id}`, or `DELETE /queue` with up to 500 ids, removes downloads as Remove does: the torrent leaves qBittorrent and its downloaded files stay. A torrent taken over stays in qBittorrent and is just no longer followed. If qBittorrent doesn't remove a torrent, that download stays in the queue and the call answers 502. `/history` lists finished downloads, and `?since=` (a date and time) gives only those sorted or removed after it, for a script that checks now and then. `/history/deleted` lists the movies removed from the library. `/torrents` lists every torrent in qBittorrent, filtered by status and by whether Javbuddy follows it, and `POST /torrents/{hash}/takeover` takes a finished one over for a movie, as Activity > Torrents does. Routes that need Prowlarr or qBittorrent answer 503 while it isn't set up, and 502 when it doesn't answer.
- **An MCP server at `/mcp`, so an AI assistant can work with your library.** Connect Claude Code, or any MCP client, with the same API key: `claude mcp add --transport http javbuddy https://<host>/mcp --header "X-Api-Key: <key>"`. It's on whenever `Api__Key` is set; set `Mcp__Enabled=false` to turn it off and keep the JSON API. Without the key, or with the wrong one, `/mcp` answers 401. What the assistant can do:
  - **Look things up:** search the library, check a list of codes, find the code in a release name, look up a release you don't have, and list or open movies (with their Cleanup review state), their scenes and their `.nfo` status, wanted movies, actors (by id or name) and their missing releases, tags, the r18.dev catalog, Discover's waiting releases (a page at a time, by studio if you like, and one in full), tasks, disk space and Javbuddy's status. It can also search Prowlarr for a movie's releases, and read the download queue and its counts, the download history (or only what finished since a given time), the movies removed from the library, and every torrent in qBittorrent. A movie can be named by its id or by its code, written any way Javbuddy understands (`118abp00001` finds `ABP-1`).
  - **Make everyday changes:** add a movie as wanted (adding one you already have just gives you that one), set Got or Missing and favorites (movies and actors), tag and untag a movie, link and unlink actors, edit metadata fields, fetch metadata from javinizer-go and then apply only the fields you pick, rescan a movie (as the web UI's Rescan does, which may crop a landscape `poster.jpg` in its folder into portrait, in place), change up to 200 movies at once, pick a movie's main version or set its VR format, mark it reviewed, snoozed or blacklisted, flag a broken video, approve tags waiting for review, run a task now, add or dismiss a Discover release, and take a finished qBittorrent torrent over for a movie so it can be sorted (this only reads qBittorrent). A change to a movie answers with a short summary of the movie afterwards (status, favorite, tags, cast, review state, `.nfo` drift), plus the fields a metadata edit changed or the versions a version edit touched, rather than the whole movie.
  - **What it can't do:** it deletes nothing (no movie, actor, tag, file or folder) and writes no `.nfo` file, apart from the tidying a task does when you run it, as it would on its schedule (Database Backup removes automatic backups past their retention; Library Maintenance removes actor images nothing uses), and a metadata edit through it doesn't create an `.nfo` where a folder has none. It only tags with tags that already exist and are approved, by name or by id and also when editing several movies, never making a new one; a tag a movie only has through a scene or highlight becomes the movie's own when you tag it. Unless you allow it, it can't start or remove downloads.
  - **Starting and removing downloads, if you allow it:** with `Mcp__AllowDestructive=true` it can also grab a release it found (sending it to qBittorrent, which starts a real download) and remove downloads from the queue and qBittorrent. Removing keeps the downloaded files: no tool deletes files, whatever this is set to.

### Changed

- **Breaking:** the video stream, subtitle and download addresses moved out of `/api`, to make room for a public API there. Movies now stream from `/stream/movies/{id}`, subtitles come from `/subtitles/movies/{id}/{index}`, backup exports from `/downloads/backups/{file}` and clip downloads from `/downloads/clips/{token}`. The old `/api/...` addresses no longer work. Javbuddy's own pages pick up the new ones after the upgrade. Only a stream or download address saved elsewhere, such as in an external player or a script, needs updating. A reverse-proxy rule written for the old paths needs the new ones too.

### Fixed

- **Removing a tag from a movie and its scenes no longer leaves an empty link behind.** "Remove tag from movie and clips" took the tag off the movie's scenes, highlights and apexes but could keep a movie-tag link with neither flag set, so the tag lingered in the database; the link is now deleted with it.
- **Remove Selected on Activity > Queue says when qBittorrent didn't remove a torrent.** It used to mark the download removed whether or not qBittorrent had deleted the torrent; now a download qBittorrent didn't remove stays in the queue with an error shown, so it can be removed again.
- **Three-letter codes starting TK, PB, RS or KS are no longer mistaken for a distributor's copy of another release.** `PBD-123`, `KSD-123` and `RSD-123` used to all reduce to `D-123` when matching the catalog and your library; only codes with four or more leading letters (`TKMIH-007`, `RSSS006`) lose that prefix now. The release catalog picks this up at its next r18.dev import.
- **Adding a release on Movies > Discover that's already in the library no longer fails.** If you added the code another way after the scan found it, **Add** used to show an error. Now the release just leaves the list, as the next scan would have removed it, and the movie you already have is left as it is.
- **Approving several tags on Movies > Tags reports the right count.** "Approved N tags." used to include selected tags that were already approved; it now counts only the tags it actually approved.

## [0.13.2] - 2026-12-13

### Fixed

- **Library Rescan marks a Missing movie as Got when its files arrive.** Files added to a library root outside Torrent sort used to leave the movie Missing until you rescanned it by hand from Movie Detail. Now the scheduled rescan, **Run now** under **System → Tasks** and **Run Library Rescan** do it too: the movie becomes Got when its folder holds a video file, the folder's `.nfo` replaces the metadata it had while Missing, and media details are read in the same run. A folder with only an `.nfo` or artwork leaves it Missing. The movie's folder is found ignoring case and zero-padding, like everywhere else in the app. A folder whose name differs from the code only in zero-padding (`SAVR-01195` for `SAVR-1195`) no longer creates a second movie, and a Got movie in such a folder is no longer reverted to Missing.

## [0.13.1] - 2026-12-13

### Changed

- **Activity > Torrents remembers its filters and sort.** Coming back to the page, through the menu or after restarting the browser, restores the search text, filters and sort you last used there. A link with its own filters or sort still shows what the link says, and **Clear filters** also clears the remembered search and filters, keeping the sort.
- **The sort wizard leads back to Activity > Torrents when you opened it there.** Its **Back to Queue** buttons then read **Back to Torrents**, for tracked and taken-over torrents alike. Opened from Queue, History or a link, it still leads to Queue.
- **Photos added together to an actor's gallery are ordered by file name.** A numbered set now reads in order in its album (1, 2, 10), however the files were picked or dropped. Numbers compare as numbers, and case and extension are ignored. A later batch still goes after the photos already there, and the newest-first views show a batch's last file first.

## [0.13.0] - 2026-12-06

### Added

- **Assign movie-level actor tags in the scene editor.** The **Movie actors** section of the clip editor now has an **Actor tags** field for the movie's tracked cast, so actor tags can be set at movie level without leaving the player for Movie Detail. They flow down to the movie's scenes, highlights and apexes, and the editor refreshes what its clips inherit at once.
- **Has trickplay movie filter.** The movie filters gain **Has trickplay** under Features, keeping the movies that have generated scrub-bar thumbnails (highlights' own trickplay doesn't count).
- **Group overlapping apexes to play as one.** In the clip editor, an apex whose playback window overlaps the previous apex can now opt into **Group with previous apex** (via the link button on its row or the checkbox in its form). Grouped apexes merge into one continuous clip spanning earliest lead-in to latest tail and are treated as a single apex unit everywhere — one card on the Scenes wall and Actor Detail (with combined actors, tags, title count, and whole-group filtering), one playlist entry in **Play all** / **Shuffle**, deduplicated count and runtime in Movie Detail's **All apexes** menu, and one merged clip in **Download clip**. Moving an apex, deleting one, or shrinking the default lead-in/tail (in Settings or through `ApexPlayback__*`) takes an apex out of its group while it no longer overlaps; its opt-in is kept, so it groups again once the windows overlap. Individual apex markers and jumps in the full movie player are unchanged.

### Changed

- In the clip editor's narrow layouts (the player's side panel, Movie Cleanup's card), a scene's, highlight's or apex's buttons (favorite, edit, delete, and play or the new group link) now stack in a column down the right of the row, so its actors and tags keep the row's width; scene and highlight buttons no longer sit on the title line. A wider editor keeps them in a row.
- **The scene editor starts a movie's first scene at 0:00.** **+ Scene** and the `m` shortcut used the player's current position even with no scenes yet; the first scene now starts at the beginning, and later ones still use the playhead.

### Fixed

- On a phone, a long actor name in the photo viewer on Actors > Photos no longer pushes the picture counter and the close button off screen; the name is cut short instead.
- **Small controls are easier to tap on a touch screen.** The Activity Queue and Backups checkboxes are larger, and the favorite hearts and highlight pins in Movie Detail's scenes and the code prefix badge respond to taps in a larger area.
- **The photo viewer's counter stays on one line on a phone** instead of breaking "1 / 9" over three.
- **The Tags toolbar no longer runs off a narrow window.** Just above the phone layout, **Create Tag** and **Run Library Discovery** now wrap onto two lines instead of widening the page.
- **The Actors table no longer widens the whole page on a phone.** On touch screens the table scrolls sideways in its own area, header and rows together.
- **System > Status no longer scrolls sideways on a landscape phone or a narrow window.** Disk Space now stacks each location above its sizes whenever the table is too narrow for its columns, and a long path there or in About wraps instead of widening the page.
- **A long file-name title no longer pushes a dialog's close button off screen.** A dialog title with a long run without spaces, such as a movie titled after its file name, now wraps inside the dialog.
- **Activity > Queue has select all on a phone.** At 900px and below the header holding the checkbox was hidden. It now stays, labelled **Select all**.
- **Missing and Activity > Torrents can be sorted on a phone.** At 900px and below their headers were hidden along with the only sort controls. Their sort buttons now stay above the list. Missing's is also reachable by keyboard.
- **Stacked tables name their values on narrow windows.** At 900px and below, where Missing, Activity > Queue, Torrents and History and System > Tasks stack their rows and drop their column titles, values such as sizes, dates, speeds and intervals are now prefixed with their column name.
- **Crop Cover and Change Portrait show the image on a phone.** In windows 768px wide or narrower the cropper collapsed to a thin line, leaving no image or crop box to drag. It now fills the dialog's width.

## [0.12.3] - 2026-12-05

### Added

- **Jasna restoration settings in Media Info.** A version restored by [Jasna](https://github.com/Kruk2/jasna) carries its settings in the file's comment tag; Media Info now shows them after the General/Video/Audio report, in a **Jasna** section (version, restoration model, detection settings, segments), one per restoration model (**Jasna: LTX**, **Jasna: BasicVSR++**) and **Jasna: Output** (codec, encoder settings, and any LUT, sharpening or upscale). A version is marked **Decensored** the first time its Jasna tag is found; changing its content type by hand afterwards sticks, also when the file is renamed. A content type you had set by hand on a Jasna file before this version is replaced once, by the first rescan. The Jasna version and restoration model are stored per version for filtering later. The next Library Rescan probes every file once more, even unchanged ones, to read the tag from your existing library.
- **Track a cast member as an actor straight from a movie's page.** On Movie Detail, **Edit Cast** now shows a **+ Track** button on each cast member who isn't a tracked actor yet. It adds them under the name the cast list uses, takes their Japanese name and photo from the movie's .nfo or local `.actors` folder when there is one, and links them to every movie they appear in. If an existing actor already matches the name, it says so instead.

### Fixed

- **Changing a movie's default version no longer leaves media from the old one behind.** Scene, highlight and apex screenshots and hover previews made from the previous main file are regenerated, queued as soon as the default changes (picked on Movie Detail or by a library refresh) along with the highlights' own timeline previews. Picking a version on Movie Detail also queues its scrub-bar timeline, even with **Generate trickplay for new movie files** off. The player shows the timeline of the version actually playing, or none if that version has no thumbnails yet. Clip media is no longer taken from another video in the folder when the recorded main file is missing; a library rescan picks the new main file. After upgrading, existing scene, highlight and apex media of movies with several versions is regenerated once, as it's needed.

## [0.12.2] - 2026-12-04

### Fixed

- **The sort wizard's "delete the torrent" step works for torrents whose files Javbuddy can't see**, such as one taken over from another qBittorrent category. The preview before deleting used to list the files from Javbuddy's own disk through the path mapping, and stopped with "Path not found" when the path wasn't mapped. It now lists the files qBittorrent itself reports for the torrent, which is what its delete (with files) removes.

## [0.12.1] - 2026-12-04

### Fixed

- **Sorting a torrent from another qBittorrent category now maps its path for javinizer-go and Javbuddy.** A path mapping usually covers only Javbuddy's category folder (for example `/downloads/javbuddy` → `/scratch/torrent/javbuddy`), so a torrent taken over from Activity > Torrents in another category was passed along unmapped. When no mapping covers a path, and both sides of a mapping end in a folder named after Javbuddy's qBittorrent category, Javbuddy now maps through their parent folders (`/downloads` → `/scratch/torrent`). A mapping that covers the path still wins.
- **The sort wizard now starts from the torrent's own folder when that folder holds a single file.** qBittorrent reports the file itself as such a torrent's content path. Scan used to pre-select only that file rather than every matched file in the folder, and the wizard opened on the Merge step asking for a folder. A single file sitting straight in the download folder is still scanned on its own.

## [0.12.0] - 2026-12-04

### Added

- **Activity > Torrents lists every torrent in qBittorrent, including ones Javbuddy didn't grab, and can sort any finished one.** Each row shows the name, size, progress, category, tags and path, and links a torrent Javbuddy already tracks to its movie and sort page. For any other torrent, **Sort** asks for the movie code (prefilled from the torrent name) and adds the movie if you don't track it yet. The torrent then goes through the usual Merge → Scan → Scrape → Organize wizard. Javbuddy doesn't tag or recategorize the torrent in qBittorrent. You can search the list by name, path or movie code, filter it by status, whether Javbuddy tracks the torrent, category and tag, and sort it by clicking a column header; the filters and sort are kept in the page's URL. Torrents with several movies in them aren't supported yet.
- **Actor photo galleries take animated GIFs and WebPs and short video clips (MP4, WebM)** (#205). They are kept as uploaded. In gallery grids they show a still and play while you hover them (not at all if your system asks for reduced motion), and the lightbox plays them muted and looping. Clips have no size limit, are always played muted, and need ffmpeg for their poster frame; GIFs and WebPs keep the image size limit. "Set portrait" on one uses its first frame. Actor portraits are still stills.

### Changed

- For a torrent added outside Javbuddy, **Remove Selected** on Activity > Queue only stops tracking it and leaves the torrent in qBittorrent. The sort wizard's **Delete via qBittorrent** also asks you to confirm that the torrent wasn't added by Javbuddy.

## [0.11.1] - 2026-12-03

### Fixed

- **Organizing a torrent through javinizer-go 1.6.4 or later no longer fails with "409 explicit cast changes require an authoritative cast version and result revision".** The poster-crop fix-up Javbuddy saves just before organizing, and the review step's "use as cover" and "remove screenshot" actions, now send the result revision that newer javinizer-go requires.

## [0.11.0] - 2026-12-03

### Changed

- **Breaking:** qBittorrent now connects with an API key instead of a username and password, and needs qBittorrent 5.2.0 or later. Password login is gone, which also fixes "login response had no session cookie" on qBittorrent 5.2 and later. After upgrading, qBittorrent shows as not configured until you add a key: generate one in qBittorrent under **Options → Web UI → API Key**, then enter it on **Settings → Connections** or set `QBittorrent__ApiKey`. The saved username and password are deleted (the URLs and category are kept), and `QBittorrent__Username` and `QBittorrent__Password` are no longer read, so remove them. Backups made before the upgrade still contain the old password in plain text.

## [0.10.1] - 2026-11-24

### Fixed

- **Downloading a clip and merging VR parts no longer wait behind background ffmpeg work.** Both are stream copies that barely use the CPU, so like video repair they now start right away instead of queuing at the ffmpeg gate behind trickplay generation or scene detection.

## [0.10.0] - 2026-11-24

### Added

- **Download a clip losslessly.** Editing a scene, highlight or apex in the clip editor now offers a **Download clip** button in the form's header, which saves just that clip through the browser, stream-copied (no re-encode), ready for an external decensoring or upscaling tool. It is a WebM when the source is VP8/VP9/AV1 with Opus or Vorbis audio, an MP4 for the usual H.264/HEVC with AAC (or MP3, AC-3, E-AC-3, Opus, ALAC) audio, and an MKV when neither fits (say, FLAC or DTS audio). The range is the one the clip player plays. A copy can only start on a keyframe, so a clip may start a few seconds early; the file name gives its real start. The clip is prepared in the image cache folder and deleted once downloaded, or about an hour later if it never is.
- **Tags can pass down to the clips inside.** A movie, scene or highlight tag has a ↓ toggle (off by default) that makes the clips inside inherit it: a movie tag reaches every scene, highlight and apex, a scene tag the highlights starting in it and the apexes in it, a highlight tag the apexes in it. Inherited tags show as muted ↳ chips that name where they come from, never as the clip's own, and count in the Scenes wall's tag filters, including the Apex tag filter. A clip can opt out of an inherited tag from its edit form. Existing tags start with the toggle off.

### Fixed

- **Writing chapters to a movie no longer waits behind background ffmpeg work.** Like video repair, `Write chapters to file…` now starts its lossless remux without waiting at the ffmpeg gate behind trickplay generation or scene detection (#199).
- **A repaired movie plays right away.** The player's video stream is now revalidated by the browser (ETag/Last-Modified from the file) instead of replaying cached bytes of the old file, so after Repair movie (or any in-place rewrite) the video is no longer choppy or unloadable until a fresh browser session.

## [0.9.2] - 2026-11-22

### Added

- **Content type is now set per version.** A movie can keep a censored and a decensored (or uncensored) file side by side: Edit Metadata has a Content type picker per version, like the VR format one, and the version list in Media Info shows a badge for non-censored versions. The primary version's content type is the movie's, so the Content Type filter and statistics work as before. Existing versions start with their movie's content type. Versions are matched by file name, so renaming a non-primary file resets its content type to the movie's.

## [0.9.1] - 2026-11-22

### Fixed

- **The Status page no longer shows "No sub-services configured." on first load.** The sub-service checks started before the page knew which integrations were configured; they now wait for that, so the services appear without a refresh (#196).
- **Leaving the Status page no longer throws "The CancellationTokenSource has been disposed."** after its background checks finished, e.g. when navigating to Tasks (#197).

## [0.9.0] - 2026-11-22

### Changed

- **Breaking:** movie discovery is now opt-in and off by default. If you use Movies > Discover, open Settings > Metadata > Studio sources after upgrading and enable your sources; until you do, the Discover link is hidden and the weekly Movie Discovery Scan does nothing. Sources you had saved as on or off keep that setting; a source you never touched is now off. Releases already found stay listed on Movies > Discover.

### Added

- **`R18Dev__Enabled` environment variable** turns the r18.dev metadata source on or off, like the Jellyfin, DeoVR and trickplay overrides. Set, it overrides the Enable setting in Settings > Metadata, which then shows it read-only.

### Fixed

- **A downloaded movie cover that isn't a decodable image no longer throws out of the poster crop.** The poster request now falls back as for any other failed cover download instead of failing with an error.
- **The movie cover crop's import-from-URL errors now use the same wording as the actor and extrafanart imports**, and a 404 says the image wasn't found at that URL.
- **Connection tests for Prowlarr, javinizer-go and Jellyfin no longer report "Connected successfully" when the server answers 200 with a non-JSON page** (e.g. a proxy login page); they report an unexpected response instead.
- **qBittorrent sessions are reused instead of logging in on every call.** Javbuddy logs in again only when qBittorrent reports the session expired. After a login that qBittorrent actually rejects (wrong credentials, or a 401/403) it stops retrying, so it no longer trips qBittorrent's WebUI ban; temporary failures (5xx, 429, network errors) are reported but retried normally. Changing the credentials in Settings, or pressing Test connection there, resumes it; the background health check never resets the state.
- **javinizer-go error messages now include the per-item details** it sends in `errors` (e.g. "Invalid request: path is required"), instead of only the summary.
- **A non-JSON response from an integration (an HTML proxy or login page served with a 200) is reported as "Unexpected response from {service}."** instead of throwing, so it no longer silently stops the Activity Queue live progress updates.
- **The Movies grid text and code-prefix filters and the Scenes, Highlights and Apex wall search treat `%` and `_` as ordinary characters**, like the header search.
- **Image downloads from URLs (imports, providers, .nfo) bypass any HTTP(S)_PROXY**, so the private-address check sees the image host rather than the proxy. Behind a proxy-only network, remote image downloads will fail.
- **Actor thumbnails from a movie's .nfo must be a supported image type** (.jpg, .jpeg, .png, .webp, .jfif); older `.tbn`, `.gif` and `.bmp` thumbs are no longer used, and provider/.nfo image URLs on a private network address are no longer fetched.
- **The docs now say that backups contain the saved integration secrets in plain text** (qBittorrent password, Prowlarr, Jellyfin and javinizer-go keys) and that the download endpoint has no login, so keep backups private or put Javbuddy behind an authenticating proxy.
- **The header search treats `%` and `_` as ordinary characters.** Typing `a_b` no longer matches `axb`, and `100%` no longer matches every title containing `100`.
- **The Jellyfin API key is sent in an `Authorization: MediaBrowser Token="…"` header instead of the `?apikey=` query string**, so it no longer ends up in request URLs that logs, traces or proxies record. Like the other integrations' credentials, it now travels in a header.
- **Provider and .nfo image downloads (movie covers, posters, actor photos) can no longer reach private addresses.** They now use the same public-address-only HTTP client as "Import image from URL", so a cover URL in a local .nfo can't make the server fetch from loopback, the LAN or cloud metadata addresses.
- **An actor `<thumb>` in a movie's .nfo can no longer point at files outside the movie's folder.** The check normalizes the folder and requires a path separator, so `../ABC-1234/x.jpg` from `ABC-123` is refused, and only supported image types are returned.
- **The clip editor and Movie Detail's scenes section reload a movie's clips from one effective-actors load** (as Movie Detail itself does) instead of one per scenes, highlights and apexes service, after every edit and whenever generated media lands.
- **Movie Detail loads a movie's scenes, highlights and apexes from one load of its effective actors** instead of three, and **"Play all" / "Shuffle" on the Scenes wall read a light playlist** (id, title, times and Jellyfin ids of the clips with a local video) instead of building every clip card in the library.
- **The Actor Photos page filters and sorts in the database.** It asks the photo service for the photos its filters match (actor, album, favorites, text, sort), instead of loading every photo once and re-filtering the list in C# on each change; The actor-name order is applied in the photo service; only "Random" is still applied in the page. The text filter now also matches kanji/kana names and ignores ASCII case only.
- **Tag discovery, "Apply Rules to Library" and "Strip Ignored Tags" now run as background jobs.** They keep going if you leave the Tags page, report their result in the sidebar, and a second pass is refused while one runs.
- **Scenes no longer re-queue media checks that cannot produce anything.** With the image cache in Thumbnails or Disabled mode, Movie Detail, the Scenes wall, Actor Detail and the clip editor now skip asking for scene media the mode never keeps, as apexes already did (one shared `IsMissingMedia` check). Highlights still ask, since that also queues their trickplay.
- **The Scenes wall loads each page's movies' effective actors once instead of up to three times.** One load now serves the scenes, highlights and apexes (and their tag roll-up), instead of one per service, and the clip media lookups use a dictionary instead of scanning the list per clip.
- **Tag discovery, "Apply Rules to Library" and "Strip Ignored Tags" no longer load the whole Movies table tracked.** They read only each movie's id and genre text, work through the library in chunks of 500 in short transactions, and write the changed genre text with `ExecuteUpdate`, so other writers are not blocked for the whole pass.
- **The Actor Photos filter box waits for a pause in typing** before filtering, sorting and regrouping every photo, and the photo search in the service now ignores ASCII case.
- **The movie filters' actor picker loads only the columns an actor's name needs** instead of every full actor row.
- **minnano-av no longer fetches the same actress page twice.** When a name search redirects straight to a performer, the page already loaded is reused for the detail lookup instead of requesting it again after another request delay.
- **Actor discovery is faster on a large library.** Scanning reads movies' .nfo files several at a time, merges candidates by name through an index instead of comparing each against all the others, and importing no longer searches the library again for a headshot the scan already found.
- **Image cache eviction deletes its database rows in batches** instead of one statement per evicted file, and the cache stats now count actor image rows instead of always reporting 0.
- **The Image Cache cleanup no longer loads its three image tables tracked.** It reads only the columns it needs without change tracking and deletes orphaned rows in batches, so a large cache no longer holds every row in memory for the sweep.
- **The Image Cache task lists each movie's extrafanart folder once instead of once per image, and now prunes cached scene, highlight and apex media whose item was deleted.** Previously those rows and files were only removed when the whole movie was.
- **Generating a poster or extrafanart stills no longer bypasses the image-conversion limit.** The frame scoring and encoding decodes now wait for a free slot like every other image conversion, so a batch of generations can't pile up native image memory.
- **Rescans no longer fully decode every poster.jpg.** The aspect ratio is read from the image header, and a poster is only decoded (under the image-conversion limit) when it actually needs cropping.
- **Jellyfin Link Sync no longer waits out a timeout per item while Jellyfin is down.** It checks the connection first and skips the run if Jellyfin is unreachable, and stops after three failed lookups in a row.
- **Library Rescan does far less filesystem work.** The subtitle, trailer, .nfo and image checks now run as one pass that finds each movie's folder once instead of four times, the run is skipped entirely when no library root is reachable, and .nfo conflict detection loads the library in chunks instead of all at once.
- **Enriching all actors no longer re-syncs the whole library once per actor.** Movie casts are re-linked once at the end of the run, and only when a name or alias changed, instead of after every actor that picked up any field such as height or cup size.
- **Activity > Queue's Refresh goes through the task launcher.** It no longer runs the qBittorrent sync itself with no cancellation, so it can't overlap a scheduled sync and stops with the app; the live progress poll moved into the queue service.
- **The backup scheduler no longer reads the database on its own loop.** The backup settings are loaded at startup and refreshed when saved, so the once-a-minute check never blocks on synchronous SQLite I/O.
- **The same scheduled task can no longer run twice at once.** The scheduler, System > Tasks, Library Import and Activity > Queue now share one guard, so two Library Rescans no longer race to import the same code and fail partway. Run now reports that the task is already running.
- **A long task no longer stalls the short ones.** Due tasks start in the background instead of one after another, so a Library Rescan or Image Cache run no longer delays the qBittorrent sync or a backup.
- **Tasks that keep no run history now remember when they last ran.** The qBittorrent sync waits its interval after each run instead of running on every tick, and a task's Next Execution on System > Tasks no longer slides forward on every refresh.
- **The Scenes wall's Highlights and Apexes views list the right actor tags.** Their actor-tag filter options were swapped, so picking a tag could return nothing or hide valid ones; the Scenes view's options now also skip hidden scenes.
- **Adding a movie whose folder already exists fills in its files and VR format.** Previously the file list, file count and VR type stayed empty until a rescan.
- **Saving the Local Library settings refreshes its tile on Metadata settings** right away, and the page no longer queries the status twice on load.
- **Library Import's tip links to Metadata settings**, where the root directories are configured, instead of Connections.
- **A throwing media-generated subscriber no longer stops the others**, and the Scenes wall and actor clips read their cards on the circuit when media finishes generating.
- **Leaving the torrent sort wizard cancels an in-flight live preview,** and Library Import, System Tasks and System Status dispose their cancellation sources.
- **Upgrading a database with case-only duplicate image or candidate codes no longer blocks startup.** The `CodeColumnsNoCase` migration now drops the later duplicate cached-image and discovered-candidate rows (disposable cache data) before rebuilding its unique indexes, including when restoring an older backup.
- **The Downloading badge and count now match Activity > Queue.** A torrent that was removed from qBittorrent or already sorted no longer keeps its movie marked Downloading or inflates the count.
- **An offline library folder no longer turns its movies back to Missing.** When one of several library roots is unreachable (an unmounted share), both the scheduled rescan and a movie's manual rescan leave movies on that root untouched instead of clearing their file, MediaInfo and image data.
- **A qBittorrent outage no longer wipes Activity > Queue tracking.** When qBittorrent is unreachable, rejects the login or returns an error, the background sync now skips that run instead of marking every tracked download as removed.
- **Merging actors no longer leaves the discarded portrait's original file behind** when the target already had a portrait.
- **Actor portraits no longer leak files when several requests ask for the same actor at once.** Concurrent cache misses now share one conversion instead of racing on the cache files and orphaning a stored original.
- **Searching actors by full name now works** ("Hatano Yui" or "Yui Hatano"), in the actor search and the merge dialog. Searching names with accented or non-ASCII letters no longer silently misses, and `%` or `_` in a search are matched literally. Tag searches got the same case-matching fix.
- **Merging two actors no longer deletes the merged-away actor's photo gallery.** Their albums and photos now move to the actor they were merged into, as already happened for unidentified performers.

## [0.8.2] - 2026-11-21

### Changed

- Movie Detail's image delete button now appears only while hovering (or focusing) an image, including on touch screens.
- The FFmpeg bundled in the Docker image is upgraded from 9.0.2 to 9.1.

## [0.8.1] - 2026-11-21

### Fixed

- **Movie Detail works on phones again.** On a narrow screen the title, badges, overview, tags and cast were squeezed to nothing beside the poster, leaving only the poster visible. In portrait the page now stacks into one column; in landscape, on small tablets and in narrow windows the poster shrinks so the details stay beside it. A cast member's actor-tag popover now opens at the bottom of the screen instead of running off its side, and the timeline's apex diamonds and highlight pins are easier to tap.
- **Clip playback no longer stalls when moving between clips of the same movie.** Next, Previous and a playlist moving on by itself could leave the next clip paused, or at the wrong spot, when it came from the same movie as the last one. The player also no longer re-seeks repeatedly while a clip is still loading. When the browser won't play a clip with sound (as phones often do once a playlist moves on by itself), the clip now plays muted, with the mute button showing it, instead of sitting paused on its first frame.
- **Tapping a playing video on a touch screen to bring back its hidden controls no longer also pauses it**, and double-tapping it to go fullscreen no longer leaves it paused.
- **The video player fits on phones.** The header's buttons no longer crowd out the movie code: the keyboard-shortcuts button and the "Open in Jellyfin" label are hidden on narrow screens (its icon remains), and the version picker is narrower. In the clip player, the seek track gets a full-width row above the buttons instead of shrinking to a sliver.
- **Phone layout fixes across the app.**
  - Search is back in the header on phones, with its results opening full width below it.
  - The menu button opens the navigation under the header wherever the page is scrolled to, instead of at the top of the page, off screen.
  - Filter and Sort menus open at the bottom of the screen instead of running past its right edge.
  - Pages use less side padding.
  - Review: the movie card no longer collapses to a thin strip with its content spilling out.
  - System → Status: Disk Space no longer makes the page wider than the screen, About rows stack their label above the value and wrap long paths, and the Image Cache purge confirmation wraps.
  - Tags: each tag's action buttons sit on one line under its name instead of in a tall column.
  - Actors: two cards a row instead of one stretched card.
  - Actor Detail: the header's name and details get most of the width next to a smaller photo.
  - Torrent Sort: file rows wrap their details under the name instead of running off the screen.
  - System → Statistics, Library Import and the Options dialog stack instead of overflowing or squeezing.
- **Controls that only appeared on hover now work on touch screens.** These are always shown there:
  - an actor card's favorite heart
  - an image's delete button on Movie Detail
  - an actor photo's details
  - the r18.dev quick search and add buttons

  A tap on an actor's name opens its tags popover, and a tap elsewhere closes it.
- **Timelines can be scrubbed by touch.** Dragging a finger along the movie or clip player's timeline shows the preview as it moves and jumps there when you let go, without starting a paused video. On Movie Detail's scenes timeline the preview follows your finger, and letting go just closes it; only a tap plays. An up or down swipe there still scrolls the page.
- **The clip player no longer shows a Cast button, and its controls hide again after you tap Next or Previous on a touch screen.** Chrome on Android drew its own Cast button over the clip, and a tapped button kept the controls on screen until you tapped elsewhere.
- **Collapsing the sidebar only applies to the wide layout.** On a phone, the menu shows its labels even when the sidebar was collapsed on a larger screen.

## [0.8.0] - 2026-11-21

### Added

- **OpenTelemetry tracing.** Set `OTEL_EXPORTER_OTLP_ENDPOINT` (or `OTEL_EXPORTER_OTLP_TRACES_ENDPOINT` for a full traces URL, such as VictoriaTraces') and Javbuddy sends traces over OTLP, showing where the time goes in a slow page load, click, API call or background job. Tracing is off, with no spans created, while no endpoint is set. The standard `OTEL_*` variables, including the `OTEL_EXPORTER_OTLP_TRACES_*` overrides, set the protocol, headers, timeout, compression, service name, resource attributes and sampling, and an unusable value stops startup with a message naming it; see [docs/configuration.md](docs/configuration.md#tracing-opentelemetry), which also lists what traces contain (movie codes in paths and tags, exception messages). `OTEL_SERVICE_NAME` and `OTEL_RESOURCE_ATTRIBUTES` now also apply to the `target_info` series on `/metrics`; with neither set, it's still `Javbuddy`.
  - HTTP requests, except health probes, `/metrics`, static files, the Blazor WebSocket, video streams and backup downloads.
  - Interactive pages: each page's first render (`Render /movies/{RouteCode}`), clicks and in-page navigations (`Navigate /actors`) as their own traces.
  - Database queries named after their operation and table (`SELECT Movies`), following the current OpenTelemetry database conventions (`db.query.text` and friends), with their SQL (literal values stripped, parameter values left out) and a per-run keyed hash of the parameter values, so a repeated query can be told apart as redundant (same hash) or a loop over different rows; r18.dev reference database lookups.
  - Outgoing calls to integrations, with query strings (and so any API key in them) replaced by `*`.
  - Failures with Error status, the standard `error.type` and an exception event.
  - Background work as one trace per scheduled task run and per queued item (trickplay, scene media, `.nfo` drift checks, new-movie artwork, clip actor refreshes), with spans for each ffmpeg/ffprobe run and its wait for a slot, MediaInfo probe, library metadata lookup and image conversion.

## [0.7.3] - 2026-11-21

### Fixed

- **No more white flash when moving between hover previews.** Moving the pointer from one scene, highlight or apex card that was playing its hover preview to another could flash the first card's picture solid white for a frame; the preview now disappears cleanly back to the card's screenshot.

## [0.7.2] - 2026-11-21

### Added

- **ffmpeg, library and freshness metrics on `/metrics`.**
  - ffmpeg runs: `javbuddy_ffmpeg_runs_total{operation,outcome}` and `javbuddy_ffmpeg_duration_seconds{operation}` (probe, still, preview, trickplay, scene_detect, concat, remux_chapters, remux_dts2pts; outcomes success, failed, cancelled; duration runs from gate slot acquired to completion, so it includes temp-file writes), `javbuddy_ffmpeg_active_processes{gate}` (gates long, short, and none for ungated runs), `javbuddy_ffmpeg_gate_queue_depth{gate}` and `javbuddy_ffmpeg_gate_wait_seconds{gate}` (long and short), and `javbuddy_ffmpeg_input_media_seconds_total{operation}` (media seconds covered by successful runs; divide by run time for the speed multiplier).
  - ffmpeg throughput: `javbuddy_ffmpeg_output_bytes_total{operation}`, `javbuddy_ffmpeg_input_bytes_total{operation}` (file sizes of successful whole-file runs only: trickplay, scene_detect, concat and the remuxes, not probe, stills, previews or highlight clips; a keyframe-only run reads less) and the `javbuddy_ffmpeg_speed_ratio{operation}` histogram (media seconds per wall second, for successful runs of a known length).
  - ffmpeg diagnostics: `javbuddy_ffmpeg_failures_total{operation,reason}` (reason bucketed from stderr: invalid_data, no_such_file, moov_atom_missing, permission, other; a failure before the process exists, such as a temp-file write error, counts as `other`), `javbuddy_ffmpeg_kills_total{operation}`, `javbuddy_ffmpeg_priority_downgrade_failures_total`, `javbuddy_ffmpeg_binary_available` (both ffmpeg and ffprobe found) and `javbuddy_ffmpeg_binary_info{version}` (read from ffmpeg itself, so present even when ffprobe is missing). Probe runs are already counted by `javbuddy_ffmpeg_runs_total{operation="probe"}`.
  - Library composition from the stored media info: `javbuddy_library_video_codec_total{codec}`, `javbuddy_library_video_resolution_total{resolution_bucket}` and `javbuddy_library_video_container_total{container}`.
  - Freshness: `javbuddy_last_backup_age_seconds` (absent while no backup exists) and `javbuddy_scheduled_task_last_success_timestamp_seconds{task}` (unix time for each currently registered task, restored from run history after a restart; run-history pruning now always keeps each task's newest successful run), for "backup or task hasn't run in N days" alerts.

## [0.7.1] - 2026-11-19

### Changed

- **DeoVR seek-bar previews are built ahead of time.** While DeoVR is enabled, the daily Image Cache task (System > Tasks) now also builds each movie's DeoVR timeline preview from its main file's trickplay, so the seek bar no longer waits for it to be built the first time the movie is opened in DeoVR. Previews already up to date are skipped, one built from an older trickplay set is rebuilt, and one whose movie no longer has trickplay is removed from the cache.
- **System > Statistics opens instantly and loads faster.** The page now appears with its loading indicator as soon as you click, instead of the previous page freezing until the numbers were ready. The "By library root" breakdown reads each movie's stored library root instead of searching the disk for every movie, and the counts and breakdowns are computed in the database. The old "(not found on disk)" row is gone: a movie is counted under the root stored at its last scan, and a Got movie not rescanned since roots were first recorded is listed under "(unknown)" until its next library rescan. "Added per month" covers the last 12 months.

### Fixed

- **Actor Detail no longer contacts Jellyfin when it loads.** Its "Open in Jellyfin" link used to ask Jellyfin for its server id on a load (waiting up to 15 s when Jellyfin was slow or down). The server id is now stored on each actor, so the link is built from stored data and no page load connects to Jellyfin. The Jellyfin link sync stores it when it links an actor, and on its next run fills it in for actors that were already linked; until then those actors, and any actor whose Jellyfin person id you enter by hand, show the plain "Jellyfin" badge instead of a link. Jellyfin is now contacted only by the link sync, the link lookup when a movie is added or rescanned, and the connection checks.

## [0.7.0] - 2026-11-15

### Added

- **Unidentified performers for amateurs and unknown actors.** Movie Detail's Edit Cast has a **+ Unidentified performer** button (with an optional label) that adds someone with no actor in the library to the movie's cast, so they can carry actor tags on the movie, its scenes, highlights and apexes, and have a photo set from their page. They are named by a label you can change, with the movie's code always shown after it in brackets (the code is fixed; only the brackets are added for display). They belong to that one movie, are never written to its `.nfo` or synced to Jellyfin, and are left out of search, stats, the Movies grid's actor filter and the clip walls' actor filter, and don't trigger the grid's "No actors listed" warning. The movie filters gain **Has unidentified actor** under Features. The Actors page hides them unless **Show unidentified** is ticked. Removing one from the cast deletes it. In Edit Cast, a camera button on their tile sets their photo from one of the movie's own images (poster, backdrop or extrafanart) through the usual crop dialog. They can't be added to another movie. Once you know who they are, **Identify...** on their page merges them into that actor, moving their tags and gallery over (their portrait only if that actor has none); the placeholder name is not kept as an alias and no `.nfo` is touched.
- **Shift+A closes an apex in the scene editor.** After A opens the Mark apex form, Shift+A sets the apex's tail so its window ends at the playhead and saves it, like Shift+H for a highlight.

### Fixed

- **Space plays and pauses again after you switch movies in the scene editor.** Closing a movie's player left its Space shortcut running on the page, which swallowed Space for the next movie's player until you reloaded.

### Changed

- **Repairing a video no longer waits behind other ffmpeg jobs.** The repair remux used to queue behind a running full-movie trickplay, scene detection, chapter remux or VR merge; it now starts right away.

## [0.6.5] - 2026-11-15

### Added

- **DeoVR's video documents carry more of a movie's metadata.** Each now includes the description, release date, studio, actors, tags, favorite flag and subtitles, plus the width, height and file size of every source, so DeoVR-compatible players such as FramePlayerX can search, filter and sort by them. Subtitles are served from a new `/deovr/subtitles/{movieId}/{index}` route, which answers 404 while DeoVR is off. Empty values are left out of the JSON.

## [0.6.4] - 2026-11-13

### Changed

- **The movie page's "Edit .nfo" menu item and editor dialog show a spinner while the .nfo loads** instead of the text "Loading…".

- **The delete confirmation and the Torrent Sort poster crop use the same dialog frame as the other dark dialogs.** Both now have a titled header with a close button and the standard footer bar; the confirmation is a little wider and the crop dialog can no longer be closed (Esc, backdrop or Cancel) while its save is running. Esc, backdrop click and focus on open work as before, and neither closes the drawer or player they open over.
- **Photo and image upload dialogs show a "Browse…" button instead of the browser's file input.** The actor photo upload dialog used the browser's own "Choose file" box; it now has the same dashed drop zone as the movie image and portrait dialogs, and all three show a Browse… button styled like the toolbar buttons. The whole zone still opens the file picker on a click and accepts dropped files.
- **The clip editor's scene and highlight rows have their favorite, edit and delete buttons on the title line.** They used to sit in a column beside the whole row, which squeezed the actors and tags into a narrow column that wrapped one tag per line; the tags now use the row's full width.

### Fixed

- **Switching between Movie Detail's Refresh and Tools menus takes one click.** With one menu open, clicking the other's button only closed the first, and a second click was needed to open the second; it now switches straight over. A click elsewhere or Escape still closes the menu.
- **Typing in Actor Missing's filter no longer re-renders every release card.** Each keystroke made every card in the grid redraw even though nothing in it changed; a card now only redraws when its own release changes.
- **Activity > Queue and History now pick up status changes that happen in the background.** A download that finished, was removed from qBittorrent, or was matched to its torrent by the periodic sync used to stay as it was on an already-open page until you reloaded it; the pages, the sidebar badge and the Movies downloading indicators now refresh when that happens.
- **A failed save or search no longer leaves a dialog or page stuck.** Several actions marked themselves busy and only cleared that when the call came back, so an error left them disabled or spinning for good: the .nfo editor's load, save, import and restore, the metadata editor's Save (which also blocked closing the dialog), the Prowlarr search and Grab (which now show the error), the actor and tag merge dialogs' search, the poster crop's source load, the actor missing page's r18.dev name save, Settings > Metadata's Import now button, and the Movies grid's loading skeleton. They now return to normal when the action fails.
- **The Play menu on Movie Detail no longer runs off the right edge of the window.** It now opens leftwards from the Play button's caret.

## [0.6.3] - 2026-11-12

### Changed

- **Scene and highlight cards on Movie Detail no longer show a tooltip over their picture.** The play button over the card's picture used to show "Play <title>" on hover; it keeps that as its accessible name only.
- **The clip player's volume slider and Loop button match the movie player's.** The volume slider pops up above the speaker icon on hover instead of always showing, and Loop is an icon (highlighted while on) rather than the word.
- **The Transgender checkbox on Actor Edit has no help text under it.** The line about the filters including or excluding the actor is gone.

### Fixed

- **The clip editor's new-scene form no longer has a large gap between Title and Start.** The scene form's styles had been split out with a rule that gave the Title field a tall flex-basis; the fields stack tightly again.
- **The delete button on Movie Detail's images is back in the top-right corner and translucent.** Its styling stopped applying when the Images section got the shared section header, so the button showed unstyled in the middle of the image on hover.
- **Hover previews fade in instead of loading in view.** A scene card's, apex marker's or editor row's preview video used to appear as soon as it was added, so its loading showed. It now stays hidden until its first frame plays, then fades in over the still. Hovering an apex marker on Movie Detail now starts its clip at once, over the apex's screenshot, instead of waiting a moment with an empty frame.
- **The CC button is part of the control bar when playing a scene, highlight or apex.** It floated over the video as a separate button; it now sits in the bar beside the volume, as when playing a full movie.

## [0.6.2] - 2026-11-12

### Added

- **Play highlights and apexes from Movie Detail's Play menu.** When a movie has highlights or apexes, the **Play** badge has a caret beside it. Its menu offers **Play movie** with the movie's length, and a row each for the highlights and the apexes showing their clip count and total running time. Clicking a row plays every clip of that kind one after another in the clip player, and its **Shuffle** pill plays them in random order.

### Changed

- **Only one actor-tag popover is open at a time on Movie Detail.** With Edit Cast on, clicking **+ tag** on another cast member now closes the open popover and opens theirs, instead of leaving several overlapping. Clicking outside the popover or pressing Escape closes it too.
- **Highlight and apex rows in the clip editor show actor names like scene rows do.** Hovering or focusing an actor's name, own or inherited, opens the popover with where the actor comes from and their actor tags; before, only scene rows had it and highlight and apex rows showed plain text.
- **Actor Detail's delete confirmation matches the other delete dialogs.** It now uses the shared dialog, so it is a little narrower, with a smaller heading and buttons; the wording, Cancel, Esc and clicking outside behave as before.
- **Every page loads about 14 KB less HTML.** The scripts that set the theme, sidebar and poster blur-up used to be pasted into every page response; they are now one cached file, so the page itself is smaller (a page was about 92 KB before compression, now about 78 KB) and the browser fetches the script once. Nothing looks or behaves differently, and the theme is still applied before the page first paints.
- **Editing a movie on Movie Detail is lighter on the server.** A tag, cast or status change, marking a movie Got or Missing, or removing it from the Cleanup blacklist used to read the whole page again: the poster, scenes, highlights, apexes, Jellyfin link, cast, actor tags and the extrafanart folder on disk. Each edit now reads only what it can have changed (a tag or status edit just the movie itself); rescans, metadata refreshes, .nfo conflict resolutions, video repairs and version switches still reload everything.
- **Activity > Queue stops asking qBittorrent for progress when nothing is downloading.** The open page polled qBittorrent every 4 seconds even when every torrent was only seeding or finished. It now polls only while a torrent is still queued or downloading, and starts again when a new grab arrives.
- **The movie player stays responsive while you type in the scene editor or hold an arrow key.** Every key pressed in the player, each character typed in the editor's fields and every auto-repeat of a held arrow, was sent to the server and redrew the player. Now only Esc and a playlist's N / P are. In a movie playlist, N and P now also stay out of the way while a dialog is open over the player, as in the clip player.
- **Hovering a scene card, a scene row in the editor or an apex marker on Movie Detail no longer redraws the page.** The preview is started by the browser, as on the Scenes wall; each hover used to be a server round trip. The preview now starts after the pointer has rested for a moment.
- **The player's volume slider appears on hover.** The slider no longer sits beside the mute button permanently: it pops up above the speaker icon while you hover (or focus) it, so the timeline gets the space back.
- **Filtering, sorting and searching the Movies page is lighter on the database.** A filter chip, sort change or search keystroke used to re-read every filter option list and the library totals on top of the count; it now re-reads only the matching count and the All / Missing / Got counts. Those library-wide lists reload when the library changes (e.g. during an import), and overlapping change notifications no longer start overlapping reloads.

### Fixed

- **The scene editor no longer hides the titlebar, scrub bar and cursor when idle.** While editing scenes you often watch or listen without touching the mouse, and the player's chrome faded out after 3 seconds. With the editor open it now stays visible; normal playback still hides it after a few idle seconds.
- **Hovering an actor's name in the clip editor no longer shows "Jump to this scene" beside the tag popover.** Scene, highlight and apex rows passed their seek tooltip down to the actor names, so the browser's tooltip appeared next to the actor-tag popover. Actor names now show only the popover (or nothing, when they have no tags); the rest of the row keeps its seek tooltip, and clicking still seeks.
- **Movie Detail's badges wait until the page is ready.** Right after opening a movie from another page, the page shows briefly before it can respond, and a click on the **NFO** conflict, **Blacklisted from Cleanup** or content-type badge in that moment did nothing. These badges are now disabled for that moment, like the toolbar buttons already were. (#155)
- **Dropdowns on the Movies, Actors, Actor Detail, Actor Photos, Missing and Scenes pages close the same way.** Open **Columns** on the Actors page and then **Filter**, and Columns used to stay open beside it; opening one dropdown now closes the others. A click outside a dropdown or Escape closes it too (Escape puts keyboard focus back on its button), where the Actors and Movies **Sort** dropdowns closed only when they lost focus, after a short delay, and the Movie Detail **Primary version** menu ignored Escape.
- **Moving between pages now moves keyboard focus and screen readers to the new page's heading everywhere.** Discover, Settings, System > Backups and the Not Found page had no top-level heading, so after navigating to them focus stayed on the link that was clicked; System > Status and Tasks had several, and now have one. These pages look the same as before.
- **The Missing heading on an actor's Missing page matches the Missing page's.** It was larger and bold; it now uses the same size and weight as the other page titles.
- **Selecting text in a dialog's field no longer closes the dialog.** Dragging a text selection out of an input and releasing the mouse over the dimmed backdrop counted as a click outside and closed the dialog, discarding what you had typed (the metadata and .nfo editors, tag and actor dialogs, the settings drawers, delete confirmations, the poster crop and the player). A dialog now closes only when the click both starts and ends on the backdrop.
- **A failed "Add to Library" on a movie preview shows its error instead of hanging.** When the lookup or save failed, the button stayed on "Adding…" with no explanation; it now returns to "Add to Library" with the error shown above the details. The same reset now applies to the busy buttons on Activity > Queue, System > Status, Tags and the tag and actor dialogs, so a failed action no longer leaves them disabled.
- **Opening another movie from Movie Detail starts clean.** Following a link to another movie (the related releases shelf, the header search) kept a few leftovers of the previous one: the toolbar could stay on "Loading…" with Edit .nfo disabled when the .nfo was being loaded as you left, and a cover notice's warning style, a version-menu or delete error, or the player's start time could carry over.
- **Saving a crop before the image has loaded no longer saves the whole image.** In Torrent Sort's poster crop, Save was available as soon as the dialog opened, and clicking it before the poster had loaded saved the uncropped poster. Save now waits for the cropper, and while the image is still loading it says so instead of saving. Movie Detail's cover crop and the actor photo upload get the same check. Torrent Sort's crop also now says when the poster can't be displayed.
- **The apex row's tooltip and the A key's help name the real lead-in.** In the clip editor, an apex row said "Jump to 5 s before this apex" and the shortcut help said the same for **A**, but both jump by the apex's own lead-in, or the default from Settings > UI. The tooltip now shows that apex's lead-in.
- **Actor Detail's Content Type filter can exclude a type.** Clicking a content type a second time now excludes it, as on the Movies page; before, the filmography could only include types, and the Movies page's exclusions were not available there. Actor Detail now shares the Movies page's filter code, so the two stay in step.
- **Disabled toolbar buttons look disabled on Actor Detail, Actor Edit, Actor Missing and Torrent Sort.** They are dimmed, and on Actor Edit, Actor Missing and Torrent Sort no longer light up on hover, as on Movie Detail.
- **The toolbar's back button is styled.** On Movie Detail, Actor Detail/Edit/Missing and Torrent Sort it showed as a plain blue underlined link; it now matches the other toolbar buttons.
- **Play all / Shuffle shows the full timeline.** The Movies page's player drew a bare scrub bar; it now marks the playing movie's scenes, highlights and apexes, and the H / A jump keys work, as on Movie Detail.
- **The app no longer slows to a crawl after a few movies of Play all / Shuffle.** Each movie the player moved on from kept downloading its video in the background. After about six, every new video, image and page load waited behind them: the next movie took ages to start, posters stopped loading, and an old movie could even be heard playing behind the new one. The player now stops the previous movie's video when it moves on, and the last one's when it closes. This also applies to Movie Detail's player when switching versions, and to Review mode. In a playlist of VR movies, the VR 2D view now shows each new movie instead of staying on the first one.
- **Keyboard shortcuts work in fullscreen.** In the player (Play all / Shuffle on the Movies and Scenes pages, and the movie player), **N** and **P** (and Esc, to close after leaving fullscreen) did nothing once the video was fullscreen, because entering fullscreen moved keyboard focus out of the player. Focus now moves to the fullscreen player. In Review mode, **N** also keeps fullscreen on when it moves to the next movie, instead of dropping out of it.
- **Test connection no longer saves environment settings.** On a connection configured by environment variables (Prowlarr, Javinizer, Jellyfin, qBittorrent, challenge solver), **Test connection** copied the environment values, API keys and passwords included, into the database. It now leaves the database alone, and the button no longer stays on "Testing…" if the test fails unexpectedly.
- **Activity > Queue shows a new grab right away.** A release grabbed elsewhere appeared only after a manual refresh when the queue was empty.
- **Ctrl+F no longer toggles fullscreen in the player.** The **F** shortcut also fired with Ctrl, Cmd or Alt held, so the browser's Find couldn't open. It now also stays out of the way in editable fields and while a dialog is open.
- **The Straighten slider keeps your crop box.** Dragging it in the cover and portrait croppers reset the crop box on every tick; it now stays where you put it.
- **Editor dialogs can't be dismissed mid-save.** A stray click outside the Edit Metadata or .nfo editor (or its × button) closed it while saving or restoring, discarding unsaved edits; the portrait and cover croppers likewise stay open while saving, deleting or fetching.
- **Esc closes dialogs right away.** A dialog took keyboard focus only after you clicked or tabbed into it, so Esc did nothing until then; it now focuses itself when it opens. Esc also now closes Poster Options, Actor Options, Edit Metadata, the .nfo editor, Media Info, Repair Video, and the .nfo push confirmation, which ignored it before. Their look follows the shared dialog style: slightly different close button and title weight, and they go full-screen at 640px wide instead of 700px.

## [0.6.1] - 2026-11-10

### Changed

- **Poster grids scroll more smoothly.** A poster card now shows a blurred stand-in of the poster (a BlurHash, as Jellyfin does) while its image loads, then fades the image in, so fast scrolling fills the grid with the covers' colours and shapes instead of empty boxes. Posters also decode off the main thread, and cards no longer make the browser re-check the rest of the grid when one mounts. The grid also keeps up with a fast scroll over a slow connection (a VPN or tunnel): it measures how fast you are scrolling and how long a load takes, and loads that much further ahead in the direction you are going. Scrolling faster than the grid can load now shows card-shaped placeholders in the empty stretch instead of a blank page, and the left menu no longer goes blank during a fast scroll through a long list (it is now as tall as the window rather than as tall as the whole page). The BlurHash is stored with the cached poster (a database migration adds the column); posters cached before this update get theirs the next time the **Image Cache** task runs, and show the plain dark placeholder until then.

## [0.6.0] - 2026-11-09

### Added

- **Import from .nfo** in the **Resolve .nfo Conflict** dialog: when the `.nfo` was changed outside Javbuddy on purpose, it adopts the on-disk file instead of overwriting it. The movie's title, dates, studio, label, series, director, plot, cast and tags are replaced by what the `.nfo` says, the metadata source becomes **Local** (so a rescan doesn't re-scrape over it), and the file is left untouched. A rating, cover URL or backdrop URL the `.nfo` doesn't carry is kept, and a missing runtime is filled from the video's duration. A cast or tag difference that Javbuddy's own normalization leaves (a name matched to an actor's main name, a tag rule, the ignore list) shows as a Javbuddy change, not as an outside edit. The button is disabled while you have unsaved manual edits.

### Changed

- **Jellyfin now only provides the "Open in Jellyfin" links.** A movie is looked up in Jellyfin by its code across the whole server, and a match stores the link only: it no longer marks the movie **Got**, and a movie whose files are gone is no longer kept **Got** because it is linked. Whether a movie is Got now comes only from the local library, so a movie that was Got only through Jellyfin turns **Missing** the next time it is rescanned. The Jellyfin link sync task and the add/rescan lookups work this way, and the Connections card for Jellyfin now shows its base URL when configured. Actor links are unchanged.

### Removed

- **Libraries to check**: Jellyfin lookups no longer depend on a library selection, so the library picker, the `Jellyfin__SelectedLibraryNames` environment variable and the "No Jellyfin libraries are selected" health warning are gone (lookups were skipped until a library was chosen; they now run as soon as Jellyfin is configured).
- **Jellyfin trickplay fallback**: the scrub bar uses only Javbuddy's own trickplay. The "Use Jellyfin's trickplay" setting and the `Trickplay__JellyfinFallback` environment variable are gone.
- **Jellyfin refresh after sorting a torrent or writing chapters**: sorting a finished download no longer asks Jellyfin to rescan its library, and writing scene chapters into a file no longer asks it to refresh that item (Jellyfin picks the changes up on its own schedule). Javbuddy no longer writes to Jellyfin at all.
- **Library filter on the Cleanup and Review pages**: it filtered by Jellyfin library name, which is no longer stored.
- A database migration drops the unused columns (the stored Jellyfin library id and name on movies, the library selection, and the trickplay fallback setting).

## [0.5.2] - 2026-11-08

### Added

- **Crop Cover** can rotate the image: **Rotate left** and **Rotate right** turn the source 90° at a time, and a **Straighten** slider (±45°, 0.1° steps) fine-tunes a crooked scan. The crop box can't leave the rotated image, so no empty corner is saved. A 90° turn resets the crop box and zoom, and a move of the slider resets the crop box but keeps the zoom (the chosen aspect ratio is kept either way). The straighten angle is applied when the cover is saved, after any 90° turns. A photo's EXIF orientation is now applied to the image before it is rotated or cropped, so the crop matches what the cropper shows.
- A newly added movie (added by code, or imported by a library rescan) whose `.nfo` has no runtime now gets its runtime from the video file's duration, if MediaInfo is on and the scan succeeds at that moment. An existing runtime is never replaced, and a folder without an `.nfo` is left alone so an `.nfo` added later is still imported. The same fill applies when a finished torrent is sorted into the library, on a manual rescan that finds a missing movie's files, and on **Refresh from local**.

### Changed

- The **Library** filter on the Movies and actor pages now filters by the local library folder a movie lives in (the last folder name of each `LocalLibrary__RootPaths` entry, such as `jav` or `vr`), not by Jellyfin library. It lists only Got movies' folders, so it works without Jellyfin. The root is recorded when a movie is scanned, imported or rescanned, so after upgrading the filter fills in as a library rescan reaches each movie. A DeoVR filter that saved a Jellyfin library name needs the library picked again.
- **Crop Cover** has a leaner layout: image sources are a strip of small thumbnails (backdrop and poster shown as icons, gallery images numbered with no "Gallery" prefix) with a single icon-only **Upload** button that offers both a file and a URL, the controls sit in one toolbar under the image, the rotate buttons are icons, and the drag hint moved to an (i) in the header. **Reset** now also clears **Straighten** and undoes 90° turns, moving **Straighten** keeps the zoom, the zoom slider follows the mouse wheel, a spinner shows while the image rotates or loads, and the controls are locked while it does. The **Change Portrait** editor for actors shares the same layout (toolbar under the image, (i) hint in the header, no preview caption, spinner while the image loads), keeping its avatar previews and its portrait-only actions.
- A movie's cast now lists each tracked actor once, under their main name. A cast name that matches exactly one tracked actor (an alias, the reversed name order, the Japanese kanji/kana or the R18Dev name) is replaced with that actor's main name, so "Mikami Yua, Riona Minami" becomes "Mikami Yua" when Riona Minami is her alias. Any name listed twice (ignoring case), tracked or not, is kept once. A name that matches several actors is kept as written, as is one whose actor's main name is itself another actor's alias. This applies on scrape, `.nfo` import, discovery and manual cast edits, and existing movies are tidied the next time actors are synced (for example after an actor or alias is added, edited or found by actor enrichment). **Refresh with Javinizer** previews the cast as it would be stored, so a scrape that only adds an alias no longer shows up as a change. Removing an alias does not undo the rename for movies already tidied.
- Runtime is no longer editable: the movie metadata editor drops its Runtime field, and the torrent-sort metadata editor shows it read-only. It comes from the scraped or `.nfo` value, or from the video's duration when missing.

### Fixed

- Syncing to the `.nfo` now creates the elements a file lacks (or has empty) — Overview (`<plot>`), original title, director, studio, label, series, release date and runtime — and the passive drift check reports them, so a value added or fetched in Javbuddy after the import reaches the `.nfo`. After upgrading, the first rescan may show drift on many movies whose `.nfo` lacks a value Javbuddy has; **Push** writes them.

## [0.5.1] - 2026-11-08

### Added

- **Play all** and **Shuffle** buttons on the Movies page, next to Options, play every Got movie with a local video file from the current filter results, in the grid's order or at random, in the player. In the player, arrows on the scrub bar (and the N / P keys) go to the next or previous movie; the last movie's Next closes it. Both are disabled when nothing matches or the Missing filter is on. (#122)
- A library rescan now queues the artwork a newly imported movie came without, generated in the background from frames of its own video once MediaInfo has scanned it (a restart or a cancelled run picks up what is left): 10 extrafanart stills when it has none, and a poster and fanart image when it has neither. Each is a toggle (on by default) in **Settings → Metadata → New movie artwork**, or the `NewMovieArtwork__GenerateExtraFanart` / `NewMovieArtwork__GeneratePosterAndFanart` environment variables. Existing images are never replaced, and a movie whose metadata already has a cover URL gets no generated poster. (#118, #119)
- The Movies page's **Content Type** filter can now exclude a type too: click a type to include it, again to exclude it, a third time to clear it. (#127)
- The Actors page can filter by release type (a Content Type group like the Movies page's: click a type to include actors with such a movie, again to exclude them) and sort by the number of movies of each type, with matching optional table columns and a count badge on grid cards while sorting by one. Counts cover all tracked movies. (#127)
- **Generate stills** can now be stopped while it is running: the Cancel button becomes **Stop**, which aborts the frame extraction and returns the dialog to idle. (#125)

### Fixed

- Closing the video player right after it opens no longer ends the page's session when a late subtitle call hits the already-closed player.
- Moving to another movie in the player (Movies' Play all / Shuffle, or switching versions) now starts a fresh video element with its own subtitle tracks instead of reusing the previous one's, so the last movie's subtitle line no longer stays on screen. (#122)

### Changed

- **Generate poster and fanart** now writes `poster.webp` and `fanart.webp` instead of JPEG files, and takes side-by-side VR frames from the left eye only.
- The default WebP quality for generated extrafanart stills is now 92 (was 85), in the Generate stills dialog and for the stills generated automatically for new movies. (#120)
- The Generate stills dialog shows a spinner on the Save button and a "Saving N images…" bar while the ticked stills are being saved (kept visible for at least 0.7 s, and no longer held back by the encoding work). (#121)
- The Generate stills dialog closes itself once the stills are saved, leaving the new images in Movie Detail's gallery; a failed save keeps it open with the error. (#123)
- **Settings → Metadata → Movies** now has a single **Local Library** tile. MediaInfo, Trickplay and New movie artwork moved into its drawer, and the tile summarizes which of them are on. (#124)

## [0.5.0] - 2026-11-07

### Added

- Movie Detail's **Tools** menu has a **Generate stills** action (for movies with a scanned local video). It splits the video (minus its first and last 10%) into slots, keeps the sharper, better-exposed of two frames per slot, and shows each still in a preview the moment it is ready, with a shimmer in place of the ones still being generated. Tick which to keep and they are saved as WebP `fanartN` images in the movie's `extrafanart` folder. You choose how many (1–20, default 10), the WebP quality, whether to add to, replace, or only generate when there are no existing images, and whether to crop side-by-side VR video to the left eye (ticked by default for VR movies). The Add Images dialog also offers it. (#104)
- The minnano-av.com actor search now accepts an actress ID (`141240`) or a full `actress<id>.html` URL (query string ignored) as well as a name, and opens that actress directly. (#114)
- The minnano-av.com actor search modal has an **Image (portrait)** row that imports the performer's image from minnano-av.com as the actor's portrait, replacing an existing one. It is ticked by default only when the actor has no portrait; if the download fails, the other fields still import and the modal shows a warning. (#116)
- The Prowlarr search modal now warns, naming each indexer, when Prowlarr skipped one because it is disabled or was temporarily blocked after repeated failures; System → Status lists the same indexers in its Health section. Nothing is shown when Prowlarr is unconfigured or unreachable. (#117)

### Changed

- The player's subtitle button is now a closed-captions icon that opens a menu: pick Off or a language (checkmark on the active one), the subtitle size (Small to Extra large) and the background (Transparent, Semi-transparent, Solid). Subtitles now default to a transparent background with a text outline. Whether subtitles are on, their size and background are remembered in the browser, so turning them off stays off for the next clip in a playlist or shuffle. (#108, #109, #110, #111)
- The minnano-av.com search modal title now separates the site name and actor name with a colon instead of an em dash. (#115)

### Removed

- **Breaking:** the WAPdB (warashi-asian-pornstars.fr) actor metadata source is gone: its Settings → Metadata tile and batch enrichment, its search modal, the combined "search all providers" modal, the Search button's provider dropdown (Search now opens the minnano-av.com modal directly) and the `Warashi__*` environment variables. Existing actors, imported fields, photos and the "WAPdB" photo albums are untouched; only the stored WAPdB settings are dropped. (#112)

### Fixed

- A subtitle cue no longer stays on screen over the next clip or movie when that one has no subtitles. (#107)
- NFO sync now adds a `<title>` to an `.nfo` that lacked one (or had it empty) when the movie has a title, placing it right after `<id>` (else as the first element). (#106)
- minnano-av.com actor detail pages whose performer name or aliases include a parenthesized qualifier (such as `みさ（同人モデル）` or `みさちゃん（FC2）`) now parse and keep the qualifier instead of failing to load or truncating at the first parenthesis. (#105)
- When minnano-av.com cannot be reached (for example, `Connection refused`), the actor search modal now shows an inline connection error instead of reporting "No matching performers found", and the server logs a single-line warning instead of a full stack trace. (#105)
- Clicking **Inspect** on an actor search result now shows a spinner on the button and a "Loading performer details…" placeholder while the details load. (#113)

## [0.4.3] - 2026-11-05

### Added

- The player shows external subtitles: `.srt` and `.vtt` files beside the video that are named after it (`ABC-123.srt`, `ABC-123.en.srt`; the suffix is the language label) are offered as tracks, the first on by default. The **CC** button over the video steps through the tracks and turns them off. SRT is converted to WebVTT on the fly; nothing is written to the library. `.ass`/`.ssa` and the VR viewer are not supported.

### Fixed

- The first search on minnano-av.com or WAPdB through a challenge solver (seen with a freshly started Trawl) no longer reports "blocked by a bot challenge": the solver sometimes returns a still-challenged page on a cold start, and Javbuddy now retries it once before giving up. (#103)
- In the player's scene editor, the keyboard shortcuts (i) popover is drawn over the **Scenes** heading and the add buttons instead of under them.
- Tags added in Javbuddy to a movie whose `.nfo` had no `<genre>` elements are now detected as `.nfo` drift ("Javbuddy changed") and are written into the file when you resolve the conflict or use **Write Javbuddy metadata to .nfo**; before, an `.nfo` without genres was never flagged and nothing was ever written to it. The `<genre>` elements are placed before the first `<actor>` with the file's own indentation. An `.nfo` with no genres is also flagged for a movie that already had tags, so after updating, such movies show up as drift until you write them. Likewise, if another tool strips the genres from an `.nfo` whose tags Javbuddy knows, it shows as an external edit.

## [0.4.2] - 2026-11-04

### Added

- A movie has a **Content Type**: Censored (the default), Uncensored or Decensored. Set it in the metadata editor; a movie first added under a date-coded uncensored studio code (`carib-010120-001`, `1pondo-010120_001`, …) or a `tokyo-hot-` code starts as Uncensored. The movie's detail page shows it next to the status, and clicking it lists every movie of that type. The **Content Type** filter on the Movies page, Actor Detail and the DeoVR group editor, and on the Scenes, Highlights and Apexes walls (which filter by the content type of their movie), keeps movies of any selected type. The value stays in Javbuddy's database and is not written to the `.nfo`.

## [0.4.1] - 2026-11-04

### Fixed

- **Generate poster & fanart** no longer fails with "Couldn't extract any frames from the video" in the Docker image, whose ffmpeg has no JPEG encoder: frames are now taken as WebP (with the same colour conversion the scene screenshots use) and converted to JPEG by the app. When extraction does fail, the message now says why.

## [0.4.0] - 2026-11-04

### Added

- Support for movies that come without metadata or artwork, such as uncensored releases. A folder with no `.nfo` is tracked with its code and the probed video details, and the Movies filter has a **Metadata incomplete** option that lists them. Saving the metadata editor on such a movie creates its `.nfo` (Tools → **Create .nfo** does the same without editing); an existing `.nfo` is never overwritten. Tools → **Generate poster & fanart** picks sharp, well-exposed frames from the video and writes `poster.jpg` (a 2:3 crop) and `fanart.jpg`, skipping any image that already exists.
- Date-coded uncensored release codes (`carib-010120-001`, `1pondo-010120_001`, `10musume-…`, `paco-…`, `muramura-…`, `tokyo-hot-n1234`) are read in full from folder and file names instead of being cut after the date.
- System → Status lists the **Challenge solver** under Sub-services once one is configured, with a live connection check, its version and a link to it.

## [0.3.10] - 2026-11-01

### Added

- The Actor Photos wall has a **Size** option (Small, Medium, Large) that changes the photo row height.
- **Challenge solver** (Settings → Connections): point Javbuddy at a [FlareSolverr](https://github.com/FlareSolverr/FlareSolverr) or compatible service such as [Trawl](https://github.com/germondai/trawl) to get minnano-av.com and WAPdB past a Cloudflare challenge, which until now looked like "no results". Once a solver is configured, minnano-av.com and WAPdB use it by default (each can be switched off on Settings → Metadata, or with `MinnanoAv__UseChallengeSolver` / `Warashi__UseChallengeSolver`); a source asks the site directly first and only repeats a request through the solver when the site answers with a challenge. A challenge that cannot be passed is now reported instead of an empty result list: the search modals say the site is protected by a bot challenge and point to the challenge solver setting, and a batch enrichment's summary counts the actors "blocked by Cloudflare". `FlareSolverr__BaseUrl` (and `FlareSolverr__MaxTimeoutMs`) set the solver from the environment.
- **System → Backups** backs up the database (not the image cache, the actor photos and trickplay in the object store, or the r18.dev data). Automatic backups run on a schedule (every day by default; the first one is made shortly after a start when none has run yet) and are deleted after a retention period (10 days by default; manual backups are kept); **Backup Now** makes one on demand. Each backup is a zip with a consistent snapshot of the database and a small manifest, listed with its Javbuddy version, size and movie, actor, tag and scene counts. **Restore** stages a backup and applies it on the next start (after **Restart now**, which needs a restart policy such as Docker's `restart: unless-stopped`), keeping the replaced database as a pre-restore backup; **Export** downloads a backup and **Import** adds one from another installation. Backups live in a `backups` folder next to the database (`Backup__Path` moves it), and `Backup__Enabled`, `Backup__FrequencyDays` and `Backup__RetentionDays` override the settings.

## [0.3.9] - 2026-10-31

### Added

- A weekly **Database Maintenance** task (System → Tasks) refreshes the database's query planner statistics and, once free pages reach 10% of the file and the disk has room for the rebuild, vacuums it, returning the space deleted rows leave behind to the disk.

### Changed

- The FFmpeg bundled in the Docker image is upgraded from 9.0.1 to 9.0.2.
- Filtering for favorite movies, scenes and actors, or retired actors, uses smaller indexes covering only those rows, and the unused torrent-hash index is dropped.
- Importing or enriching an actor no longer adds an alias another actor already has, matching what adding an alias by hand already enforced.

### Fixed

- Tag names, actor names and actor aliases are now unique ignoring case in the database itself, not only in the app's checks, and two actors with the same single name (no last name) can no longer both be saved. Any such duplicates in an existing database are kept but renamed with the first free " (2)", " (3)"… suffix during the upgrade, so they can be merged with the Merge tools (a renamed actor keeps its old name as an alias, so its movies stay linked); an alias an actor has twice in different case is removed.
- Duplicate checks for tag and actor names, aliases, ignored tags and replacement rules no longer miss a name with non-ASCII letters (e.g. "ū") that matches only in different case.
- Movie codes are now case-insensitive in the image cache, the torrent history and actor photos too, as they already were for movies, so an image cached under `abc-123` is found and replaced for `ABC-123` instead of being duplicated. The upgrade fails on a database that already holds the same code twice in different case in the image cache or the candidate list; delete the database file to recreate it.

## [0.3.8] - 2026-10-26

### Added

- The Movies, Actor Detail and DeoVR filters gain Release year, Runtime, Bitrate and File size sliders, and the Actor section gains a Cast size slider (how many linked actors a movie has). Features gains "Has favorite actor" and "Has retired actor".
- Genre, Studio, actor Name and Actor tag filter options can be excluded: clicking an option includes it (✓), clicking again excludes it (✕, struck through), and a third click clears it. Excluding is not offered for Studio while browsing all r18.dev releases.
- New sorts: Code (natural order ignoring case, so ABC-2 comes before abc-10), Bitrate, Scenes, Highlights, Apexes and Cast size.

### Changed

- The Favorites sort is now Date favorited: favorites first, most recently favorited first (or oldest first when reversed), then everything else by code. Actor Detail now honors it too, where it previously fell back to Added.
- The Filter menu's NFO drift group now sits inside Features, below the feature options.

### Fixed

- Long actor tags, and tags under a parent, are no longer cut off in the cast pills on Movie Detail or in the actor-tag hover popovers; they wrap instead.

## [0.3.7] - 2026-10-25

### Changed

- DeoVR's list thumbnails are now each movie's fanart downscaled to an 800px JPEG and kept in the image cache, instead of the full-size original or the remote cover, so DeoVR's lists load faster. A WebP fanart now gets a thumbnail too. While DeoVR is enabled, the Image Cache task builds them ahead of time; any not built yet are built on first request.

## [0.3.6] - 2026-10-22

### Changed

- The video player's header and scrub bar (or clip controls) now overlay the video instead of taking space above and below it, so the video fills the whole player and no longer resizes when the controls hide.

## [0.3.5] - 2026-10-20

### Fixed

- The video player's hidden controls stay hidden when the next clip starts (e.g. while playing scenes), in and out of fullscreen, instead of reappearing.
- Scrubbing the Scenes timeline on Movie Detail shows the "Generating previews…" placeholder with progress while the movie's trickplay is being generated, as the player does, and switches to thumbnails once it's ready.

## [0.3.4] - 2026-10-19

### Changed

- The Movies, Actor Detail and DeoVR filters replace "Has scenes" with a Scenes range, and add Highlights and Apexes ranges. Each is a slider from 0 to the most any movie has; dragging the top thumb to the end means "or more". A saved "Has scenes" becomes Scenes 1 or more.

## [0.3.3] - 2026-10-19

### Added

- Actors have a "Transgender" checkbox on Edit Actor, shown as a badge on Actor Detail. The Actors list can filter to transgender actors or exclude them, and the Actress Attributes filter on Movies, Scenes & Highlights and the DeoVR lists gains a Transgender group (Only / Exclude) once any such actor is in view.

### Changed

- Actor tag pills on Movie Detail show a subtag with its parent ("Hair › Long"), and the "+ tag" search stays open after adding one so several tags can be added in a row.

## [0.3.2] - 2026-10-17

### Added

- Poster Options has a "Show Versions Badge" option (on by default). A movie with several file versions shows "N versions" as a badge in the poster's bottom-right corner, instead of in the text under the poster.

### Fixed

- Scrolling the Movies page no longer blanks the grid, jumps the scrollbar or shifts rows when some posters had an extra or wrapped line under them, e.g. "N versions" with the Size line hidden. Every poster card is the same height again: the version count moved onto the poster as a badge, and size, quality and status lines are cut off with "…" instead of wrapping.

## [0.3.1] - 2026-10-17

### Changed

- ffmpeg work now runs in two lanes of one job each. Scene stills, hover previews and highlight-clip trickplay no longer wait behind a long job such as full-movie trickplay, scene detection, a chapter remux, a repair or a VR merge. Long jobs now run one at a time on every machine, where before two could run on machines with four or more cores.

## [0.3.0] - 2026-10-17

### Added

- Multi-select filters have a "Match all" checkbox beside Select All and None (shown once two or more values are selected): a row must have every selected value instead of any. It is on the Movies page's Genre and Actor tag filters and the Scenes page's Tag, Actor tag and Apex tag filters; for actor tags, one actor must have them all. Off by default, saved with the other filters, and turned off again when fewer than two values are left selected (#68).
- The r18.dev catalog's Genre filter shows its "Match all" checkbox in the same place, beside Select All and None.

### Changed

- Browsing r18.dev releases, the status counts and the Add New suggestions reuse one snapshot of your library for up to 10 seconds instead of reloading every movie on each call (each keystroke in the wizard). Adding, removing or changing movies refreshes it immediately (#57).
- Images fetched from a metadata provider's URL (movie covers and backdrops, actor portraits) are now downloaded with a 30 s timeout, a 20 MB cap and an image content-type check, like the "from URL" imports. Javinizer posters, Warashi images and `.torrent` files (10 MB) are size-capped too, so a wrong or hostile URL can no longer fill the server's memory (#58).
- Only one or two ffmpeg jobs run at a time (two on machines with four or more cores), however many of the scene-media, trickplay, repair, VR-merge and scene-detection queues have work. Before, they all decoded video together and could saturate the CPU and memory. ffmpeg now logs errors only, and cancelling a probe stops its ffprobe process (#59).
- The Tags page search, the Missing page text filter and the add-tag and add-actor search boxes wait for a short pause in typing (250 ms) before searching, instead of querying and re-rendering on every keystroke (#60).
- An actor's page filters and sorts their movies once per change instead of several times on every render, so typing in the filter box or toggling a filter is quicker on large filmographies (#62).
- The database is now always kept in SQLite WAL mode, so pages keep loading while a background task writes instead of waiting for its commit. Databases Javbuddy created were already in WAL mode (EF Core sets it when it creates the file), so the `-wal` and `-shm` files next to the database are not new; the app now also switches a database created some other way, and logs a warning and keeps the previous journal mode on a filesystem that can't support WAL. Connections now use `synchronous=NORMAL` in WAL mode, a lock wait timeout and a larger page cache, and the `-wal` file is trimmed back to 64 MB after a checkpoint instead of keeping its largest size (#55).
- The Movies page's status counts and "Added" sort, the Jellyfin library filter, the NFO-drift counts and filter, the stale clip-actor refresh and the scheduler's last-run lookup use new indexes instead of scanning the whole table (#55).
- Finished scheduled-task runs older than 90 days are deleted daily; each task's latest run is always kept (#55).
- The image cache size on the metrics endpoint is only recalculated while something is scraping `/metrics` (the first pass runs at startup, and the first scrape after a quiet spell starts a refresh straight away), and the cache directory is walked once instead of once per file type. The System page's own stats are unchanged. Actor images and actor photos regenerated from their stored originals now count toward the image cache size limit, which previously relied on that per-minute walk to notice them (#56).
- The System page's uptime clock now ticks in the browser, so an open System page no longer re-renders on the server or sends an update every second (#61).
- Hover previews on the Scenes wall start sooner: the pointer only has to rest on a card for 75 ms (was 150 ms), and the preview video begins loading right away.
- Actor name matching now ignores full-width (ideographic) spaces everywhere, not just in the torrent sorter, so "山田　花子" matches "山田 花子" and "山田花子" when linking cast, merging and importing actors (#34).
- Upgraded to .NET 11 RC2 (`11.0.0-rc.2.26504.105`), including EF Core and the `dotnet-ef` tool (#53).

### Fixed

- The Scenes timeline's hover preview on the movie detail page no longer plays forward by itself; its frame follows only the pointer position (#69).
- The System page's uptime no longer jumps by an hour when daylight saving time starts or ends while the app is running.
- Task durations of a day or more on the System > Tasks page show their days (`1d 01:00:00`) instead of wrapping back to `01:00:00`.

## [0.2.4] - 2026-10-11

### Changed

- Apex cards on the Scenes wall show a screenshot, like highlights, and play their preview only while hovered. Before, every card in the window loaded and decoded its own preview video, which stalled scrolling on the Apexes view. Screenshots of existing apexes are generated in the background the next time the wall shows them, and the card shows its generating placeholder until then (#33).
- Hovering a card on the Scenes wall or an actor's clip sections no longer goes through the server: the preview now plays in the browser, after the pointer has rested on the card for a moment. Before, every card the pointer crossed (including cards sliding under a still pointer while you scrolled) cost a round trip and a re-render, and started its preview download (#33).

## [0.2.3] - 2026-10-11

### Fixed

- The Scenes, Highlights and Apexes wall loads each window of cards much faster, so scrolling it no longer outruns the loading (#33). Opening a window used to run dozens of queries per movie on it. It now loads all of them together.

### Removed

- The no-op service worker, which Chrome flagged as adding navigation overhead. Installing the app from Chrome's menu still works; browsers that already have the worker drop it on their next update check.

## [0.2.2] - 2026-10-10

### Fixed

- Movie Detail's Genres editor: hovering a tag that comes from scenes, highlights or apexes now explains that removing it also removes it from them; before, the tooltip could be missing.
- Movie Detail's Genres editor: an actor tag left on the movie by an earlier version is now removed directly, without the scenes-and-highlights confirmation that didn't apply to it.
- Removing a tag from a movie together with its scenes, highlights and apexes either completes in full or changes nothing.

## [0.2.1] - 2026-10-10

### Changed

- Actor tags no longer become plain tags on the movie: they stay on their actors, so they no longer appear in Movie Detail's Genres, `MetaGenres` or the `.nfo`. The Movies grid's actor-tag filter, the Scenes wall and the cast pills work as before. A leftover link from an earlier version is dropped by Apply Rules to Library or the next edit of that movie's clips.

### Fixed

- Movie Detail's Genres editor: tags the movie only has because a scene, highlight or apex carries them showed a remove button that did nothing. They now show dashed and muted while editing, and removing one asks for confirmation, then removes the tag from those scenes, highlights and apexes too.

## [0.2.0] - 2026-10-10

### Changed

- The Movies page's Genre filter now nests subtags under their parent, like the Actor tag filter and the Scenes wall.
- Docker image: MediaInfo now comes from the `MediaInfo.Wrapper.Core` NuGet package (bumped to 26.10.0, which ships generic Linux runtime identifiers) instead of the distro's `libmediainfo0v5`; only its `libcurl3-gnutls` and `libmms0` dependencies are installed from apt.

### Fixed

- Clip tag refreshes and actor discovery imports now retry or skip only on a duplicate-key database error, not on any constraint error (a foreign key or NOT NULL failure now surfaces as the real error).
- Screen readers now announce an actor's tags (and where an inherited actor comes from) when the actor gets focus on a scene, highlight or apex row or card.
- Deleting a tag that has subtags on Movies › Tags (the main list or Actor Tags) now shows an error message instead of breaking the page's connection.
- Removing an actor from a scene, highlight or apex now also removes their actor tags on it, so the Scenes wall's tag filter no longer matches a clip the tagged actor has left, and the movie drops a plain tag only that actor's tag gave it.
- Deleting, ignoring, renaming, merging or re-parenting a tag, or making a tag an actor tag, now re-checks the affected movies for `.nfo` drift (in the background, so a tag on hundreds of movies doesn't block the Tags page).
- Two refreshes of the same movie's clip tags running at once no longer fail on a duplicate tag link (they now run one at a time).
- In the video player's VR 2D mode, the projection picker now fades out with the scrub bar and header when the player is idle, and comes back with them.
- The VR 2D player no longer has a second fullscreen button over the video; the player's own fullscreen button (and the F key or a double-click) does the job.
- Movie Detail's Delete dialog no longer offers "Delete files from disk" for a movie with no files on disk, such as a wanted movie.

### Added

- Actor tags: tag one actor within a movie, scene, highlight or apex (blonde or brunette, say) from Movie Detail's cast section and the scene editor, and filter by them on the Movies grid and the Scenes wall, alone or together with an actor ("Mei, brunette"). They flow down from the movie to scenes, highlights and apexes per actor, and roll up like other clip tags. A movie also gets each actor tag as a plain tag, so they reach its genres and `.nfo`. They nest one level (hair › long), and a parent tag matches its subtags in the filters. Manage them under **Movies > Tags > Actor Tags**, laid out like the main tags (search, sort, create, set parent, rename, delete, filter the Movies grid by one); they can't be added to a movie or clip as plain tags or merged. An existing genre ("Blonde" from metadata) becomes an actor tag from the main tags list, as long as no scene, highlight or apex carries it: it leaves its movies' genres, since a genre doesn't say which actor it describes, and an actor tag nothing uses becomes a plain tag again. On Movie Detail they show as small colored pills under each cast member (the first two, then "+N"), with all of them, and those only the movie's clips carry, in a hover popover (hovering an actor on a scene row or an "All scenes" card shows their tags too); **Edit Cast** adds a "+ tag" pill with the same search box as the movie's tags.
- The VR 2D player now opens automatically, with the matching projection, for a movie whose VR format is VR180 SBS or Fisheye SBS (in the video player and the Review card). The VR 2D button still turns it off.
- Getting started: a "Folder permissions" section covering the non-root container user, checking and fixing mount ownership, and common access errors.
- Add a movie: a spinner and "Searching for metadata…" status show while the metadata lookup runs.

## [0.1.2] - 2026-10-08

### Fixed

- Docker ARM64 image: publish the app assembly for ARM64 instead of defaulting to x86-64.

## [0.1.1] - 2026-10-08

### Changed

- Docker image: MediaInfo now comes from the distro's `libmediainfo0v5` package instead of native libraries copied out of the NuGet cache.
- Docker image: FFmpeg is now a minimal build from the upstream release source (decode everything; encode only WebP and VP9), replacing the full static build.
- Docker image: now based on the chiseled `aspnet` image (no package manager), with the native libraries it needs copied in and a small busybox shell for `docker exec <container> sh`. Together with the FFmpeg change, the image shrinks from about 940 MB to about 478 MB.
- Docker image: published images now carry an SBOM and build provenance attestations. FFmpeg itself is built from source, so it does not appear in the SBOM.

### Added

- Docker image for `linux/arm64`, published as one multi-architecture tag alongside `linux/amd64`.

## [0.1.0] - 2026-10-06

First release.

### Added

- Movie tracking with Missing / Downloading / Got status. Add by code, import folders already on disk, or add from Discover. Movies grid with search, faceted filters and sorting, and a Missing list.
- Movie detail: metadata and cover-crop editing, cast and tags, media info, multiple file versions, VR / 3D format detection, and `.nfo` viewing, editing and conflict resolution.
- Review and Cleanup modes to go through the library one movie at a time, and Discover for new and upcoming studio releases.
- Tag library with replacement and ignore rules.
- Actor directory with profile data from javinizer-go, r18.dev, WAPdB and minnano-av, per-actor missing releases, photo galleries, merging and aliases.
- Built-in browser player with local or Jellyfin trickplay, scenes, highlights and apexes, a Scenes wall, VR 2D viewing, and optional DeoVR support.
- Prowlarr search, qBittorrent queue and history, and the Torrent sort wizard that organizes finished downloads into the library, including multi-part VR merge.
- Jellyfin ownership sync and "Open in Jellyfin" links.
- System pages: status and health checks, scheduled background tasks, and library statistics.
- Docker image with FFmpeg and MediaInfo bundled, configured through the UI or environment variables.

[Unreleased]: https://github.com/javbuddy/javbuddy/compare/v0.21.0...HEAD
[0.21.0]: https://github.com/javbuddy/javbuddy/compare/v0.20.1...v0.21.0
[0.20.1]: https://github.com/javbuddy/javbuddy/compare/v0.20.0...v0.20.1
[0.20.0]: https://github.com/javbuddy/javbuddy/compare/v0.19.3...v0.20.0
[0.19.3]: https://github.com/javbuddy/javbuddy/compare/v0.19.2...v0.19.3
[0.19.2]: https://github.com/javbuddy/javbuddy/compare/v0.19.1...v0.19.2
[0.19.1]: https://github.com/javbuddy/javbuddy/compare/v0.19.0...v0.19.1
[0.19.0]: https://github.com/javbuddy/javbuddy/compare/v0.18.0...v0.19.0
[0.18.0]: https://github.com/javbuddy/javbuddy/compare/v0.17.1...v0.18.0
[0.17.1]: https://github.com/javbuddy/javbuddy/compare/v0.17.0...v0.17.1
[0.17.0]: https://github.com/javbuddy/javbuddy/compare/v0.16.1...v0.17.0
[0.16.1]: https://github.com/javbuddy/javbuddy/compare/v0.16.0...v0.16.1
[0.16.0]: https://github.com/javbuddy/javbuddy/compare/v0.15.0...v0.16.0
[0.15.0]: https://github.com/javbuddy/javbuddy/compare/v0.14.4...v0.15.0
[0.14.4]: https://github.com/javbuddy/javbuddy/compare/v0.14.3...v0.14.4
[0.14.3]: https://github.com/javbuddy/javbuddy/compare/v0.14.2...v0.14.3
[0.14.2]: https://github.com/javbuddy/javbuddy/compare/v0.14.1...v0.14.2
[0.14.1]: https://github.com/javbuddy/javbuddy/compare/v0.14.0...v0.14.1
[0.14.0]: https://github.com/javbuddy/javbuddy/compare/v0.13.2...v0.14.0
[0.13.2]: https://github.com/javbuddy/javbuddy/compare/v0.13.1...v0.13.2
[0.13.1]: https://github.com/javbuddy/javbuddy/compare/v0.13.0...v0.13.1
[0.13.0]: https://github.com/javbuddy/javbuddy/compare/v0.12.3...v0.13.0
[0.12.3]: https://github.com/javbuddy/javbuddy/compare/v0.12.2...v0.12.3
[0.12.2]: https://github.com/javbuddy/javbuddy/compare/v0.12.1...v0.12.2
[0.12.1]: https://github.com/javbuddy/javbuddy/compare/v0.12.0...v0.12.1
[0.12.0]: https://github.com/javbuddy/javbuddy/compare/v0.11.1...v0.12.0
[0.11.1]: https://github.com/javbuddy/javbuddy/compare/v0.11.0...v0.11.1
[0.11.0]: https://github.com/javbuddy/javbuddy/compare/v0.10.1...v0.11.0
[0.10.1]: https://github.com/javbuddy/javbuddy/compare/v0.10.0...v0.10.1
[0.10.0]: https://github.com/javbuddy/javbuddy/compare/v0.9.2...v0.10.0
[0.9.2]: https://github.com/javbuddy/javbuddy/compare/v0.9.1...v0.9.2
[0.9.1]: https://github.com/javbuddy/javbuddy/compare/v0.9.0...v0.9.1
[0.9.0]: https://github.com/javbuddy/javbuddy/compare/v0.8.2...v0.9.0
[0.8.2]: https://github.com/javbuddy/javbuddy/compare/v0.8.1...v0.8.2
[0.8.1]: https://github.com/javbuddy/javbuddy/compare/v0.8.0...v0.8.1
[0.8.0]: https://github.com/javbuddy/javbuddy/compare/v0.7.3...v0.8.0
[0.7.3]: https://github.com/javbuddy/javbuddy/compare/v0.7.2...v0.7.3
[0.7.2]: https://github.com/javbuddy/javbuddy/compare/v0.7.1...v0.7.2
[0.7.1]: https://github.com/javbuddy/javbuddy/compare/v0.7.0...v0.7.1
[0.7.0]: https://github.com/javbuddy/javbuddy/compare/v0.6.5...v0.7.0
[0.6.5]: https://github.com/javbuddy/javbuddy/compare/v0.6.4...v0.6.5
[0.6.4]: https://github.com/javbuddy/javbuddy/compare/v0.6.3...v0.6.4
[0.6.3]: https://github.com/javbuddy/javbuddy/compare/v0.6.2...v0.6.3
[0.6.2]: https://github.com/javbuddy/javbuddy/compare/v0.6.1...v0.6.2
[0.6.1]: https://github.com/javbuddy/javbuddy/compare/v0.6.0...v0.6.1
[0.6.0]: https://github.com/javbuddy/javbuddy/compare/v0.5.2...v0.6.0
[0.5.2]: https://github.com/javbuddy/javbuddy/compare/v0.5.1...v0.5.2
[0.5.1]: https://github.com/javbuddy/javbuddy/compare/v0.5.0...v0.5.1
[0.5.0]: https://github.com/javbuddy/javbuddy/compare/v0.4.3...v0.5.0
[0.4.3]: https://github.com/javbuddy/javbuddy/compare/v0.4.2...v0.4.3
[0.4.2]: https://github.com/javbuddy/javbuddy/compare/v0.4.1...v0.4.2
[0.4.1]: https://github.com/javbuddy/javbuddy/compare/v0.4.0...v0.4.1
[0.4.0]: https://github.com/javbuddy/javbuddy/compare/v0.3.10...v0.4.0
[0.3.10]: https://github.com/javbuddy/javbuddy/compare/v0.3.9...v0.3.10
[0.3.9]: https://github.com/javbuddy/javbuddy/compare/v0.3.8...v0.3.9
[0.3.8]: https://github.com/javbuddy/javbuddy/compare/v0.3.7...v0.3.8
[0.3.7]: https://github.com/javbuddy/javbuddy/compare/v0.3.6...v0.3.7
[0.3.6]: https://github.com/javbuddy/javbuddy/compare/v0.3.5...v0.3.6
[0.3.5]: https://github.com/javbuddy/javbuddy/compare/v0.3.4...v0.3.5
[0.3.4]: https://github.com/javbuddy/javbuddy/compare/v0.3.3...v0.3.4
[0.3.3]: https://github.com/javbuddy/javbuddy/compare/v0.3.2...v0.3.3
[0.3.2]: https://github.com/javbuddy/javbuddy/compare/v0.3.1...v0.3.2
[0.3.1]: https://github.com/javbuddy/javbuddy/compare/v0.3.0...v0.3.1
[0.3.0]: https://github.com/javbuddy/javbuddy/compare/v0.2.4...v0.3.0
[0.2.4]: https://github.com/javbuddy/javbuddy/compare/v0.2.3...v0.2.4
[0.2.3]: https://github.com/javbuddy/javbuddy/compare/v0.2.2...v0.2.3
[0.2.2]: https://github.com/javbuddy/javbuddy/compare/v0.2.1...v0.2.2
[0.2.1]: https://github.com/javbuddy/javbuddy/compare/v0.2.0...v0.2.1
[0.2.0]: https://github.com/javbuddy/javbuddy/compare/v0.1.2...v0.2.0
[0.1.2]: https://github.com/javbuddy/javbuddy/compare/v0.1.1...v0.1.2
[0.1.1]: https://github.com/javbuddy/javbuddy/compare/v0.1.0...v0.1.1
[0.1.0]: https://github.com/javbuddy/javbuddy/releases/tag/v0.1.0
