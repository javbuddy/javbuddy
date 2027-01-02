# Library Guide

How Javbuddy expects your collection to be organized, how to bring an existing one in, how finished downloads get sorted into it, and what to do when your services see different paths. For the full on-disk format (`.nfo` dialects, `.actors/`, subtitle and VR naming) see [local-library-format.md](local-library-format.md). For every setting, see [configuration.md](configuration.md).

## Folder layout

Javbuddy reads your library straight from disk. You give it one or more **root folders** (`LocalLibrary__RootPaths__0`, `__1`, …, or **Settings → Metadata**), and:

- **Each movie has a folder of its own**, named after its release code, with the video directly in it.
- That folder sits directly in a root, or inside one or two **group folders**, such as one per studio.
- Javbuddy doesn't look inside a movie's folder for another one: in `ABCD-123/ABCD-123/ABCD-123.mp4` it finds no video.

```
/media/jav/            ← a root
├── ABCD-123/          ← one movie, named by code
│   ├── ABCD-123.mp4
│   ├── ABCD-123.nfo
│   ├── poster.jpg
│   └── fanart.jpg
├── EFGH-456/
│   └── EFGH-456.mkv
└── Example Studio/    ← a group folder, not a movie
    └── ABCD-124/
        └── ABCD-124.mp4
```

Keep videos and `.nfo` files out of the group folders themselves, and don't give one a name that looks like a code (`Example2020`, `2024-01`): Javbuddy can take it for a movie and not look inside. Javbuddy also doesn't delete the files of a movie in a group folder; you do that by hand. The exact rules, including which folder names are recognized and what happens when two folders fit one movie, are in [Folder layout](local-library-format.md#folder-layout).

You can use several roots to separate your collection, e.g. `/media/jav` and `/media/vr`. A drive can also be mounted on a group folder inside a root: while it's offline and leaves that folder empty, its movies [stay as they are](#importing-an-existing-collection). If unmounting removes the folder itself, make it a root of its own instead.

Everything beside the video is optional. A `.nfo`, `poster.*`, `fanart.*`, `extrafanart/`, a `-trailer` video, subtitles and a `.actors/` folder are picked up when present. If you use javinizer-go to organize, it writes these for you once its [layout](getting-started.md#javinizer-go-settings) fits. See [local-library-format.md](local-library-format.md) for details.

**If you let javinizer-go organize your files**, whether through Torrent sort or on its own, set up its sorting layout first: test the connection under **Settings → Connections** and press **Set up sorting layout**. With its defaults (`ABCD-123/ABCD-123 [Studio] - Title (2024)/ABCD-123-poster.jpg`) Javbuddy adds the movie without its video, metadata and artwork. Torrent sort then uses the layout by itself; for sorts you start in javinizer-go, pick the `javbuddy` profile there. What it sets is in [javinizer-go settings](getting-started.md#javinizer-go-settings).

## Importing an existing collection

1. Add your library folder as a root, either with `LocalLibrary__RootPaths__0` or under **Settings → Metadata**. Nothing is scanned until at least one root is set.
2. Open **Movies → Library Import** (`/add/import`) and press **Run Library Rescan**.

Every movie folder with a video is added as **Got**, with its `.nfo`, poster and fanart read from disk. A folder that belongs to a movie you already track isn't added again: a **Wanted** movie whose folder holds a video file becomes **Got**, with the folder's `.nfo` replacing the metadata it had while Wanted, and any other tracked movie is left as it is. A folder with only an `.nfo` or artwork leaves the movie Wanted. A folder counts as the movie's when its name, or the code within it, matches the movie's code, ignoring case, zero-padding (`VLVO-0135` for `VLVO-135`) and a missing hyphen (`VLVO135`). A new folder whose name holds more than the code, such as `ABCD-123 [Studio] - Title (2024)` or `ABCD-123-F`, is added as `ABCD-123`. To keep it as `ABCD-123-F`, add a movie with that code before the rescan. When another folder already goes by `ABCD-123`, the longer one is added under its whole name. A newly imported movie that has no poster, fanart or extrafanart gets them generated from its own video in the background (WebP files written into its folder, never replacing an existing image); turn that off under **Settings → Metadata → New movie artwork**. It's the same task as **System → Tasks → Library Rescan**, so it also reads media details (resolution, codec, duration), subtitles and trailers for the whole library. A large library takes a while the first time. Progress is shown on the button.

A scheduled rescan (once a day) keeps picking up folders you add later, including the files of a movie you track as Wanted, so after the first import you rarely need to run it by hand. A movie you add by its code is **Got** right away when its folder is in the library and holds a video, for example one you deleted in Javbuddy while keeping its files.

An `.nfo` that can't be read (damaged, empty, still being written, or without read permission) never replaces what Javbuddy has stored. A Wanted movie with such a file still becomes **Got** and keeps its metadata, and the rescan's result names it. Once the file is fixed, the next rescan reads it: a movie without metadata takes it over, and for any other movie the differences show up as an `.nfo` conflict to review.

**Refresh → Rescan** on a movie's page does the same for that one movie. It also asks javinizer-go, unless the details came from an `.nfo` or the movie was imported from a folder without one, but only to fill in what is empty: a title, tag or actor you changed stays, and so does everything javinizer-go doesn't find. A field you emptied on purpose is filled again. To take newer values from javinizer-go, choose **Refresh → Refresh with Javinizer** and tick the fields to replace. For a movie you removed scenes from, the runtime isn't ticked by itself, because javinizer-go gives that of the whole release.

A **Got** movie whose folder is gone goes back to **Wanted** at the next rescan. That doesn't happen while its library folder can't be read: when the folder is missing, or when it is empty although Javbuddy has movies in it, as the mount folder of an unmounted drive is. This also covers a folder inside it that held movies and is now empty, such as a drive mounted at `/media/vr` in the library folder `/media`. The movies are then left as they are, and **Library Import** and a movie's **Refresh → Rescan** say so. The same goes for a folder you emptied on purpose, so use **Mark as Wanted** on its movies, or delete them in Javbuddy.

A folder Javbuddy has no permission to read says nothing about the movies in it. While there is one in the library, movies in it stay as they are and no other movie goes back to **Wanted** either, since it may have been moved in there. The rescan's result says how many folders it couldn't read, and the log names them.

Up to 0.17.0 a rescan added such a folder twice: as `ABCD-123`, and as a second movie with the whole folder name as its code. Javbuddy doesn't remove those second movies. To clean up, open the one you don't want and delete it with **Delete files from disk** left unchecked, because both use the same folder. It isn't added again.

If a movie lacks metadata (no `.nfo`), open it and fetch it through javinizer-go, or use **Edit Metadata**.

## Releases of wanted movies

A movie you add before anyone has released it can turn up on your indexers weeks later. Javbuddy can look for it: tick **Search for wanted movies regularly** under **Settings > Connections > Prowlarr**. It is off by default, because the searches count towards your indexers' limits.

Every hour, unless you change the settings below, Javbuddy then

- reads the newest releases of your indexers, in one request, and looks for every wanted movie in them;
- searches up to 10 wanted movies one by one, 30 seconds apart, those not searched for the longest time first. While nothing is found, a movie is searched daily for two weeks, then weekly, and monthly after about three months. One that has a release is checked weekly.

A movie isn't searched on its own before its release date, nor while it is downloading. A release counts when its title has the movie's code and it has at least one seeder. When Prowlarr can't be reached, or skips all its indexers, the run stops and the movies are tried again later. Turning the search off stops a run before its next search.

The settings under the checkbox change how it works:

- **Check every** sets how often this happens, from every hour to once a day.
- **Minimum seeders** is what a release needs to count as available. A new minimum counts for each movie from its next search on.

Under **Advanced**:

- **Movies per check** is how many movies are searched one by one, or none, to only check the newest releases.
- **Search a movie again** sets how often that happens while nothing is found. **Less often over time** is the pace described above. A movie that has a release is checked weekly, or monthly with **Every month**.
- **Indexers** limits the search: untick **All**, then the ones to leave out, for example one with strict limits. Only releases from the ticked ones then count as available. A search you open yourself still asks all of them.

What was found shows in two places:

- **Missing** has an **Available** column, and a filter for the movies you can grab now.
- The number next to **Missing** in the sidebar counts the movies with a new release. Opening the movie or its search takes it off the count.

**Search all** on **Missing** searches every released movie without a known release now, instead of a few per run. It leaves out the ones searched in the last 24 hours, so after a cancelled or interrupted run you can press it again to go on with the rest. It searches them one by one without the wait between searches, so a long list uses up your indexers' limits faster; the button first says how many movies there are. The search goes on in the background, and you can cancel it on **System > Tasks**. The regular runs wait until it is done, but it keeps checking the newest releases. One failed search doesn't end it, three in a row do. The button is there while the regular search is on.

Javbuddy never grabs anything by itself, and it stores only the numbers, not the releases: opening the search asks Prowlarr again. Each run is listed on **System > Tasks** as **Wanted Release Search**, where you can also start one.

## Sorting a finished download

**Torrent sort** turns a finished download into a library folder. Open **Activity**, find the download and press **Review**, or [sort it from the list](#sorting-from-the-queue-page). Everything is on one page with three sections, and nothing moves until you press the button at the end:

1. **Files**: Javbuddy has javinizer-go scan the download and picks the movies in it. Videos much smaller than the largest one are left out when they are named as a sample or don't have the movie's code in their name; the file browser says why, and you can still tick them. If nothing is unclear, the movie is looked up right away and this section is a single line; **Change** opens the files again. Otherwise tick what you want to sort. The file browser shows folders as *javinizer-go* sees them; ticking a folder selects its videos, and **Auto-select** picks every movie in the open folder. The selected files are listed by movie. For VR parts you can change the order, the merge name (which names the chapters and is the movie's code unless you change it) or keep them separate, and a video without a code in its name can be given one.
2. **Match**: every movie once, with its metadata, poster and screenshots. **Edit metadata** changes them, **Wrong movie?** looks it up under another code, and **Leave out** keeps its files in the download; **Put back** undoes that. If javinizer-go isn't sure who somebody in the cast is, Javbuddy asks here.
3. **Result**: the destination, i.e. the library folder to move into, the parts that are merged first, and the final folder and file names. It warns when Javbuddy won't be able to read them; **Fix this** corrects the [sorting layout](getting-started.md#javinizer-go-settings), and your edits stay. What still needs an answer is counted next to the button.

**Sort into library** (or **Merge and sort**) adds the download to the sort queue. The files are moved out of the download, so the torrent can't seed them any more, unless you set up [Keeping torrents seeding](#keeping-torrents-seeding). Downloads are sorted one at a time in the background, so you can leave the page and prepare the next one. A sort that is waiting or merging can still be taken out. The movie becomes **Got** once its files are in the library. If Javbuddy restarts or loses contact with javinizer-go meanwhile, it goes on once both are running again. If a sort fails, its page shows why and offers **Try again**; the other sorts go on.

A download can hold several movies. Each has its own files, merge and questions, and a movie Javbuddy doesn't have yet asks for **Add to Javbuddy** (it is added once sorted) or **Leave out**. If there are several, **Add all to Javbuddy** at the top answers for all of them. When some are ready and others aren't, the button says **Sort 2 of 3**: the ready ones are sorted now, and the page keeps the rest for later, with the metadata you edited. The download only counts as sorted once every movie is sorted or left out. If you leave out everything that is left, press **Mark as sorted**.

VR parts are merged with ffmpeg into one video named after the movie, next to the parts in the download's folder, so Javbuddy needs to reach that folder itself (see the App prefix of a [path mapping](#when-the-services-see-different-paths)) and needs free space for the merged video. The merged file keeps every audio and subtitle track of the parts. Parts whose tracks differ, or with subtitles an MP4 file can't hold (such as SRT inside an MKV), can only be sorted without merging.

**Delete the download afterwards** removes the torrent and its files from qBittorrent once the movie is in your library. You can also do that on the page later. With several movies it waits until every one you keep is in the library, and what you left out under **Match** is deleted too. The download also stays when a video that could be another movie or a part isn't in your library, even a small one; ads and samples don't count. Javbuddy refuses it when the files could be your library's only copy, for example when the torrent downloads straight into a library folder. It also refuses when another torrent in qBittorrent uses any of the same files (cross-seeding), and names that torrent; to stop seeding only this one, remove it in qBittorrent without deleting its files. It finds them by their paths and by the symbolic links in the other torrents' folders. For a folder it can't see, it goes by size: if a torrent there has a video of the same size, the download stays until Javbuddy can check whether it is the same file. For that, mount the folder in Javbuddy's container too, and add a [path mapping](#when-the-services-see-different-paths) with a Javbuddy prefix if its path is a different one there. You can also delete the download in qBittorrent yourself. One case it can't recognize: a folder mounted at two different paths in Javbuddy's container looks like two folders with hard-linked files, so a torrent that uses the same files through the other path doesn't stop the delete. If you delete it on the page and no video in the library has the same size as the torrent's files, which is normal after merging VR parts, Javbuddy lists both sides with their sizes and deletes the files only after you confirm that separately. Check first that the video in your library is complete.

Destination aliases are set with environment variables on Javbuddy, one `Name`/`Path` pair per destination:

```yaml
environment:
  Javinizer__DestinationAliases__0__Name: jav
  Javinizer__DestinationAliases__0__Path: /media/jav
  Javinizer__DestinationAliases__1__Name: vr
  Javinizer__DestinationAliases__1__Path: /media/vr
```

The `Path` is the folder **as javinizer-go sees it**, and it should be one of the library roots Javbuddy scans (as *Javbuddy* sees it), so the sorted movie shows up in your library. With the same mount paths in every container, those two are the same string.

### Sorting from the Queue page

**Activity > Queue** sorts downloads without opening each one. Javbuddy looks up the movie of a download as soon as it finishes, which moves nothing; for the others, for example torrents you added to qBittorrent yourself, press **Look up**. It then checks whether anything needs your attention:

- every file has a match, and it is the movie you downloaded; in a pack, Javbuddy has the other movies too
- no actor is unclear, and the title, date, cast and maker are there
- Javbuddy can read the planned folder
- VR parts have a clear order and the same codec and resolution
- there is enough disk space
- if you have a seeding goal for a tracker, qBittorrent says which tracker the torrent uses

A download that passes is listed under **Ready to sort**. **Quick sort** adds it to the sort queue with the destination it was looked up for; **Sort selected** adds every ticked one that is ready. Anything else is under **Needs you** with the reason. If the only question is whether two names are the same actor, **Same person** answers it there. Giving the actor the other name as an alias answers it too, and Javbuddy then checks the download again by itself. For the rest press **Review**.

Downloads are sorted one at a time, and the ones that wait are listed in their order. To change it, drag a download by the handle on its left, or select the handle and press the up and down arrow keys; **Move to top** makes it the next one. Click a heading to fold its group. Your browser remembers which groups are folded, and your place on the page while its tab is open.

### Sorting unattended

**Settings > Automatic sorting** decides what happens without you:

- **Get finished downloads ready** (on by default) looks up each finished download, one at a time.
- **Sort them when every check passes** (off by default) also adds it to the sort queue. The checks are those of the Queue page, plus that you don't have the movie yet, which can be turned off. A download that fails one waits under **Needs you**. A download you take out of the queue, or whose page you have open, is left to you.
- **Delete downloads after sorting** (off by default) ticks **Delete the download afterwards** for every sort, also those you start yourself. You can change it for each one. If your library or qBittorrent can't be reached right after the sort, the download stays under **Sorted, still seeding** on the Queue page, which says why, and Javbuddy tries again until you untick **Delete download** there.
- **Sort into** is the destination to use.
- **Leave these indexers to me** lists the indexers set up in Prowlarr and those of past downloads: downloads from a ticked one are never sorted or deleted unattended. For trackers that only want you to seed for a while, see [Keeping torrents seeding](#keeping-torrents-seeding). Torrents you added to qBittorrent yourself are always left to you.

### Keeping torrents seeding

Some trackers ask you to seed for a while. Under **Settings > Automatic sorting > Keep seeding**, press **Add a tracker** and pick the indexer from the list, which has the ones set up in Prowlarr and those of past downloads, or type the tracker's host such as `tracker.example`, which also covers torrents you added to qBittorrent yourself. Then enter a ratio, a number of days, or both; with both, whichever is reached first counts.

- The torrent's files stay in the download, and your library gets a copy of them. They take up the space twice until the download is deleted. A merged VR video isn't part of the torrent, so it is moved as usual while its parts keep seeding.
- **Activity > Queue** lists these torrents under **Sorted, still seeding** with their ratio and days from qBittorrent.
- **Delete the download afterwards** waits until the goal is reached, and you can change your mind on the Queue page until then. Without it, the download stays. The checks before deleting are the same as for any other download; if one fails, the download is kept and its sort page says why. If your library or qBittorrent can't be reached just then, Javbuddy tries again, first after a minute and later once an hour, and the Queue page says why the last try failed. While qBittorrent can't be reached at all, nothing is tried or shown; Javbuddy goes on once it answers again. To delete the download without waiting, choose **Delete download…** next to it, which opens its sort page.

A rule applies to downloads sorted after you saved it. Changing or removing it doesn't affect those already seeding. If qBittorrent stops a torrent at its own share limit first, the goal isn't reached, so set that limit at least as high.

## When the services see different paths

Javbuddy, javinizer-go and qBittorrent each talk about files by the paths in *their own* container. If a download is `/downloads/complete/ABCD-123` to qBittorrent but `/data/torrents/ABCD-123` to javinizer-go, passing the first path along fails.

The easiest fix is avoiding the problem: mount the same host folders at the same path in every container (see [Getting Started](getting-started.md#1-plan-your-folders)).

Otherwise, add a **path mapping** under **Settings → Connections → Path Mappings**. One mapping describes one folder as all three see it:

| Field | Meaning | Example |
|---|---|---|
| qBittorrent prefix | The folder as qBittorrent reports it | `/downloads/complete` |
| javinizer-go prefix | The same folder as javinizer-go sees it | `/data/torrents` |
| Javbuddy prefix (optional) | The same folder as Javbuddy sees it. Needed for VR part merging, for matching the destination to your library, and for telling whether another torrent uses the same files | `/mnt/torrents` |

Javbuddy rewrites paths between them using the longest matching prefix. A prefix of `/` matches every path that starts with it. A path that matches no mapping is used unchanged, except for the category case below. You can add several mappings, for example one for downloads and one for the library.

A torrent sorted from another qBittorrent category (Activity > Torrents) sits next to Javbuddy's category folder rather than inside it. When no mapping covers its path and both sides of a mapping end in a folder named after Javbuddy's qBittorrent category, Javbuddy maps through the parent folders instead. For example, `/downloads/javbuddy` → `/scratch/torrent/javbuddy` also maps `/downloads/tv/ABCD-123` to `/scratch/torrent/tv/ABCD-123`. The Javbuddy prefix works the same way when it also ends in that folder. That only works when the other containers can see the parent folder, and when the category's folder carries the category's name. Otherwise, add a mapping for the other category's folder.

With environment variables you can set a single mapping (`PathMapping__QBittorrentPrefix`, `PathMapping__JavinizerPrefix`, `PathMapping__AppPrefix`). When set, it overrides the ones in the UI.

If Torrent sort finds no files, the path is the first thing to check: edit it to the folder as javinizer-go sees it, then add a mapping so future downloads pre-fill correctly.

## When a video doesn't play

Javbuddy streams your files as they are and doesn't convert them, so the browser has to support the format. MP4 with H.264 video and AAC audio plays everywhere. Many browsers can't play `.avi` files, and some can't play `.mkv` files or HEVC (H.265) video. A movie whose video no common browser can play, such as VC-1 or another Windows Media format, has the badge **Won't play in a browser** instead of **Play**. If it has another version that plays, make that the primary one under **Versions**. **Won't play in a browser** under **Features** in the **Filter** menu of the Movies page finds all such movies.

- **"This browser can't play this video"**: the browser doesn't support the format, or couldn't read the file, for example because it is damaged right at the start. Try another browser, pick another version in the player's version list, or use **Open in Jellyfin** if you set Jellyfin up, which can convert a video while it plays.
- **"This browser plays this video's sound but can't show its picture"**: the browser supports the file's sound but not its video format, for example HEVC on a computer that can't decode it. The same ways on apply.
- **"Skipped a damaged part of the video"**: the file is damaged at that point and the browser refused to play on, so the player went on a little later. The rest plays as usual. To get the missing seconds back, download the file again.
- **"This video file is damaged, and this browser can't play past the damaged part"**: skipping up to about a minute didn't help, or the damage goes on to the end of the video or clip. What comes before it can still be played: press Play or seek back. Some browsers, such as Firefox, play on through damage that stops Chrome. Otherwise download the file again.
- **"The connection to the video file was lost"**: the server or the network went away while the video played. Close the player and open the video again.
- **"Video file not available locally."**: the file was moved or deleted, or its drive is offline. In Play all, **Next** goes on to the next one.
