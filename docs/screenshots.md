# Screenshots

All screenshots show a fictional demo library (generated covers, made-up titles and cast), not real content.

**Dark** · [Light](screenshots-light.md)

## Movies

The library grid with status, filters and sorting.

![Movies grid](assets/movies-dark.png)

## Filtering

The Filter menu on the Movies grid combines filter groups: library, video (resolution, scan type, codec, VR / 3D format, bitrate and file size), content type, studio, label, genre, features (including `.nfo` drift), clips, what was watched, release year, runtime and, under **Actor**, the cast's profile data. Selected groups show a count, the grid and the status tabs update as you go, and the × next to the Filter button clears everything at once.

Actor filters work on the profile data of the people in a movie's cast: cup size, height, bust, waist, hips, age, transgender (only or exclude) and name. Actor tag filters by the tags given to an actor in a movie. Cast size filters by the number of people. This shows movies whose cast includes someone with cup size C or D who is 163 cm or taller.

![Actor filters: cup size and height](assets/filter-actor-cup-height-dark.png)

The Genre and Clips groups of the menu: the Drama and Romance genres, and movies that have one to three scenes.

![Filter menu: genre and clips](assets/filter-menu.png)

Codec, under **Video**, and Studio, which has a search box and can select all at once.

![Filter menu: codec and studio](assets/filter-combined.png)

Cup size is a set of toggle buttons and Age is a range slider. Here cup size B or C and ages 28 to 34.

![Filter menu: actor cup size and age](assets/filter-actor-age.png)

Filters from different groups combine, so any mix of these narrows the grid further.

## r18.dev catalog

With the r18.dev source enabled, the Movies page's **All releases (r18.dev)** view browses the whole r18.dev catalog, newest first. Typing a code or title in the filter narrows it as you type. Here `PCRN` returns that studio's releases, each marked Wanted, Got or, when untracked, with its release date, with the status buttons above counting each state. Untracked releases can be added or searched for straight from the card.

![r18.dev catalog search](assets/r18dev-search-dark.png)

## Movie detail

The whole page for a movie with scenes, highlights, apexes, favorites and extra images: the scene timeline with highlight and apex markers, highlight and scene cards, and the image row.

![Movie detail](assets/movie-detail-full-dark.png)

## Trickplay and previews

Hovering the scene timeline on Movie detail previews the movie at that moment from its trickplay frames. Here the pointer is at 49:33, and the frame comes from the whole movie's trickplay, which has one frame every 10 seconds.

![Movie trickplay on the scene timeline](assets/movie-trickplay.png)

A highlight has its own, denser trickplay, generated for just its range. Hovering a highlight's marker below the timeline scrubs through it, so the frame is much closer to the exact moment.

![Dense trickplay for a highlight](assets/highlight-trickplay.png)

Hovering an apex marker pops up its own short preview clip, with its tags and time.

![Apex preview](assets/apex-preview.png)

## Scene editor

A movie's scenes, highlights and apexes as one tree next to the player, with tags and performers per scene.

![Scene editor](assets/scene-editor.png)

## Removing scenes

**Tools > Remove scenes…** on Movie detail cuts whole scenes, or the footage outside them, out of the video file to save disk space. Hovering the timeline previews that moment, with a red border on a part marked for removal, and the dialog shows roughly how much space it frees. The **Keep only** menu selects everything except the scenes with an actor, a tag, a favorite or a highlight, as a start you can still change. This can't be undone: the original file is deleted.

![Remove scenes dialog](assets/scene-removal-dark.png)

## VR 2D view

Side-by-side 180° and top-bottom 360° VR videos open in a flat 2D view that you drag to look around, with the projection they were made with. Full-size 3D films (3D FTAB and 3D FSBS) show one eye as a normal picture. The VR button in the player's bar, offered only for VR videos and for 3D films that aren't half-size or MVC, picks the projection or switches the view off; it works in the full-window player, as here, and in Review and Cleanup.

![VR 2D view of a side-by-side video](assets/vr-player.png)

## Image viewer

The full-screen viewer for a movie's extra images and actor photos: previous/next, zoom, and the original file.

![Image viewer](assets/image-viewer.png)

## .nfo conflicts

When a movie's `.nfo` file and Javbuddy's own metadata no longer agree, Movie detail shows a badge that opens this comparison. Import the file, save Javbuddy's version over it, or edit the result by hand.

![Resolving an .nfo conflict](assets/nfo-conflict-dark.png)

## Review

Step through the library one movie at a time in the built-in player: check its cast, tags and scenes, then move on to the next one. The Cleanup mode next to it is where you snooze, blacklist or delete movies.

![Review](assets/review-dark.png)

## Cleanup

The same walk through the library, for making room: delete a movie, snooze it for 90 days, or blacklist it so it no longer comes up here. Both can be undone under **Edit metadata** on the movie's page. **Repair Video** fixes a video whose frame times are broken.

![Cleanup](assets/cleanup-dark.png)

## Library Import

Adds the movies already in your library folders and shows the result of the last scan.

![Library Import](assets/library-import-dark.png)

## Discover

New and upcoming releases from studio sites, ready to add to your wanted list. Search them, show only released or upcoming ones, only some studios or only releases with actors in your library, and sort them or turn off grouping by studio. With real studios, a row of their logos above the list jumps to each one.

![Discover](assets/discover-dark.png)

The **Swipe** view shows one release at a time: drag the cover right to add it, left to dismiss it, or use the buttons or the arrow keys. **Undo last** takes the last one back. Phones start with it.

![Discover, one release at a time](assets/discover-swipe-dark.png)

<img src="assets/discover-swipe-phone-dark.png" alt="Discover on a phone" width="300">

## Missing

Every tracked movie you don't own yet, in one list. With the regular search for wanted movies on, **Available** shows how many releases your indexers have for each, and the filter above narrows the list to those. The number next to Missing in the sidebar counts the movies with releases you haven't looked at yet.

![Missing](assets/missing-dark.png)

## Release search

Searching for a movie asks your Prowlarr indexers for its code and lists the releases with size, seeds and age. Grab sends one to qBittorrent.

![Prowlarr search results for a movie](assets/prowlarr-search-dark.png)

## Activity queue

Downloads grouped by what has to happen next. One that passes every check gets a Quick sort button; one that doesn't says why. Those still downloading show their live progress, speed and remaining time from qBittorrent.

![Activity queue](assets/activity-queue-dark.png)

## Sorting a download

The sort page moves a finished download into your library with the help of javinizer-go. You check the files, the match and the resulting folder before anything is moved.

![Torrent sort](assets/torrent-sort-dark.png)

## Scenes

Scenes from the whole library, filterable by actor and tag, with Play all and Shuffle.

![Scenes wall](assets/scenes-dark.png)

## Actors

Tracked actors with their photos and "needs attention" filters.

![Actors](assets/actors-dark.png)

## Actor detail

An actor's profile (birth date, measurements, cup size, Japanese name), photo albums, movies, and every scene, highlight and apex they appear in.

![Actor detail](assets/actor-detail-dark.png)

## An actor's missing releases

An actor's releases in the r18.dev catalog, split into untracked, wanted and got, so you can add or search for the ones you don't have.

![Missing releases of an actor](assets/actor-missing-dark.png)

## Photo editor

Changing an actor's portrait: upload a file or import a URL, then crop with a square, free-form or 2:3 box and a zoom slider, with a live avatar preview. Save the crop, or upload the full image.

![Actor portrait editor](assets/photo-editor-dark.png)

The same cropper is used for movie covers. Here a wide DVD cover is cropped to its front panel, with a preview of the result.

![Cover cropper](assets/cover-crop-dark.png)

## Merging actors

Duplicate actors can be merged into one. The dialog suggests a target, summarizes what moves (movies, metadata, external IDs, cached photos), saves the duplicate's name as an alias of the target and can update the actor name in linked `.nfo` files.

![Merge actors dialog](assets/merge-dialog-dark.png)

## Actor photos

Every actor photo in the library on one page, filterable by actor and album.

![Actor photos](assets/actor-photos-dark.png)

## Tags

The tag library, with a review queue for newly discovered tags.

![Tags](assets/tags-dark.png)

## Connections

The outside services Javbuddy works with, and whether each one is set up. Click a tile to change its settings.

![Settings, Connections](assets/settings-connections-dark.png)

## Statistics

The library in numbers and charts, on six tabs; most names and bars lead to the movies behind them. **Overview** has the totals, how the library grew, and how many movies are owned or have scenes.

![Statistics, Overview](assets/statistics-dark.png)

**Library** breaks it down by studio, resolution, codec, the month a movie was added, subtitles and release year.

![Statistics, Library](assets/statistics-library-dark.png)

**Storage** shows what takes the most space, what removing scenes and deleting movies has freed, and what was grabbed from which indexer.

![Statistics, Storage](assets/statistics-storage-dark.png)

**Actors** ranks them by movies, runtime, size or clips, and charts their age at release, height and cup size.

![Statistics, Actors](assets/statistics-actors-dark.png)

**Scenes** has averages, where in a movie its apexes fall, and the most used tags and tag pairs.

![Statistics, Scenes](assets/statistics-scenes-dark.png)

**Watched** shows what was played: by month, the most played movies and clips, and the most watched actors.

![Statistics, Watched](assets/statistics-watched-dark.png)

## Wrapped

A year of watching as a full-screen story, opened from the Watched tab of Statistics. Every card can be saved as an image.

![Wrapped, the first card](assets/wrapped-opening.png)

There are up to 15 cards. These are the days you watched, what each month was about, your top actors, your top tags as a cocktail, the actors you discovered, and the movies you added.

| | |
| --- | --- |
| ![Wrapped, calendar](assets/wrapped-calendar.png) | ![Wrapped, month by month](assets/wrapped-months.png) |
| ![Wrapped, top actors](assets/wrapped-actors.png) | ![Wrapped, top tags](assets/wrapped-taste.png) |
| ![Wrapped, new actors](assets/wrapped-discoveries.png) | ![Wrapped, added movies](assets/wrapped-library.png) |

The last card has it all at a glance.

![Wrapped, summary](assets/wrapped-summary.png)

On a phone the cards are tall. Here are the most played movies, an actor watched on their birthday, and the most played clips.

| | | |
| --- | --- | --- |
| ![Wrapped on a phone, top movies](assets/wrapped-phone-movies.png) | ![Wrapped on a phone, a birthday](assets/wrapped-phone-birthday.png) | ![Wrapped on a phone, top clips](assets/wrapped-phone-clips.png) |

## Tasks

Scheduled background jobs with run-now and history.

![Tasks](assets/tasks-dark.png)

## Backups

The database backups Javbuddy makes by itself and those you make by hand. Restore one, export it, or import one from another installation.

![Backups](assets/backups-dark.png)

## Status

What needs your attention, the API and MCP server, whether the connected services answer, the image cache, disk space, and the version you run.

![System status](assets/system-status-dark.png)
