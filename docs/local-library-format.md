# Local Library Format

Local directories are the metadata source: the app scans configured root paths (`LocalLibrary:RootPaths`) directly, rather than gathering metadata through Jellyfin's API (an earlier approach that was deliberately removed — see `docs/jellyfin-integration.md` for what Jellyfin is still used for instead). This doc is the reference for that on-disk format; the real parsing lives in `Services/LocalLibrary/LocalNfoParser.cs` (the `.nfo`), `LibraryFolderResolver.cs` (finding the folders) and `LocalLibraryClient.cs` (what a folder holds), which this doc is kept in sync with.

## Root paths

Configured via `LocalLibrary:RootPaths`, one path per folder to scan, e.g.:

- `/media/jav`
- `/media/vr`

The order can decide which folder is used when two roots hold one for the same movie (see [Two folders for one movie](#two-folders-for-one-movie)). A root that is missing, or that is empty although Javbuddy has Got movies recorded under it, counts as offline, and its movies are left as they are. The same goes for a [group folder](#where-movie-folders-can-be) that a drive is mounted on, such as `/media/vr` in the root `/media`: while it is empty or can't be read, the movies last found in it, or in a group folder inside it, are left as they are. Two limits:

- If unmounting removes the mount folder itself while other folders are left beside it, that looks the same as deleting it, and its movies go back to Wanted at the next rescan. Make such a folder a root of its own instead of the one above it.
- Which group folder a movie is in is recorded when a rescan finds it. A movie not found since the update that added this could be in any group folder of its root, so it's left as it is while one of them is empty (the ignored system folders [below](#where-movie-folders-can-be), such as `lost+found`, don't count). A movie last found in such a system folder could also be in another root, so an empty group folder in any root does that.

Don't put one root inside another.

## Folder layout

This section, with [Actor images](#actor-images-actors) and [Video, trailer, and subtitle files](#video-trailer-and-subtitle-files), is the layout the [compatibility contract](compatibility.md#files-javbuddy-writes) covers. What it calls *not guaranteed* can change in any release.

```
/media/vr/ABCD-123
│   fanart.jpg
│   poster.jpg
│   ABCD-123.mp4
│   ABCD-123-trailer.mp4
│   ABCD-123.nfo
│   ABCD-123.transcribed.en.srt
│
├───.actors
│       Jane Example.jpg
│
└───extrafanart
        fanart1.jpg
        fanart2.jpg
        fanart3.jpg
```

Each movie has a folder of its own, named after its code. Everything in it is optional, but a movie you track as Wanted only becomes Got once the folder holds a video. Write the fixed names (`poster`, `folder`, `fanart`, `extrafanart`, `.actors`) and the extensions of images and the `.nfo` in lower case. Other spellings, such as `Poster.JPG` or `ABCD-123.NFO`, aren't guaranteed to be read.

### Where movie folders can be

A movie's folder sits directly in a root, or inside one or two group folders, for example one per studio:

```
/media/jav/                              ← a root
├── ABCD-123/                            ← a movie
├── Example Studio/                      ← a group folder
│   ├── ABCD-124/                        ← a movie
│   └── Example Series/                  ← a group folder in a group folder
│       └── ABCD-125/                    ← a movie
└── EFGH-456/                            ← a movie
```

- **A folder is a movie's** when its whole name is the movie's code, or when a video sits directly in it.
- **Any other folder is a group folder.** Its own name isn't used, and the movies are looked for inside it. Keep `.nfo` files and videos out of it (images are fine), and don't give it a name that looks like a code: `Example2020` and `2024-01` do, `Example Studio`, `Example (2020)` and `2024` don't. Otherwise it can be taken for one movie, and the movies in it aren't found.
- **Nothing is looked for inside a movie's folder** except `extrafanart/` and `.actors/`. Videos in `ABCD-123/ABCD-123/` or `ABCD-123/CD1/` aren't found.
- **A file directly in a root** isn't picked up.
- **Ignored**, with everything in them: folders whose name starts with a dot, and those named `extrafanart`, `extrathumbs`, `sample`, `samples`, `proof`, `subs`, `subtitles`, `featurettes`, `actors` or `actor`, in any case. So are recycle bins and other system folders: `#recycle`, `@Recycle`, `$RECYCLE.BIN`, `RECYCLER`, `Network Trash Folder`, `#snapshot`, `@Recently-Snapshot`, `@eaDir`, `System Volume Information`, `lost+found` and `Temporary Items`. Only folders below a root count: the root itself, and the folders it is in, can have any name. More names may be added in a minor release.
- **Symbolic links** to a folder or a video are followed, as if it were there itself. A video that is itself a link is never rewritten, though: repairing it, writing chapters into it and removing scenes from it are refused.

Not guaranteed:

- what happens to folders nested deeper than that;
- whether a folder without a video is added as a movie;
- whether a group folder is recognized when its name looks like a code or it holds an `.nfo`.

Javbuddy currently deletes a movie's files only when its folder sits directly in a root and isn't a symbolic link. Delete the others by hand.

### How a folder name is matched to a code

A code is two to ten letters, a hyphen and a number of two to six digits, like `ABCD-123`. The letters can include digits (`T28-123`), and FC2 (`FC2-PPV-1234567`) and the date codes of uncensored studios (`carib-010120-001`) are recognized too. Name the folder exactly that and it is always found. These also work:

| Folder name | Read as | Rule |
|---|---|---|
| `abcd-123` | `ABCD-123` | Case is ignored. |
| `ABCD-00123` | `ABCD-123` | Leading zeros in the number are ignored. |
| `ABCD123` | `ABCD-123` | The hyphen may be missing. |
| `[Studio] ABCD-123 Title (2024)` | `ABCD-123` | Other text around the code is ignored, in brackets or not. |
| `2024-01-05 ABCD-123` | `ABCD-123` | A release date in front isn't taken for the code. |
| `ABCD-123-F`, `ABCD-123 [4K]` | `ABCD-123` | A suffix or version isn't part of the code, unless you track a movie with the whole name as its code. |
| `ABCD-123 + ABCD-124` | `ABCD-123` | With several codes, the first one counts. |

The first three rows are about finding the folder of a movie you already track. A new movie gets its code as the folder spells it, so `abcd-123` is added as `abcd-123`.

A folder that holds a video but has no code in its name is a movie too, with the whole folder name as its code.

Not guaranteed: other separators, such as `ABCD_123` or `ABCD 123` for `ABCD-123`; and extra zeros or a missing hyphen in a code that isn't just letters and a number, such as `T28-123`. Write those as the code is written.

### Two folders for one movie

A movie reads one folder. Files from two folders are never combined, so to keep several versions of a movie, put them in the same folder. When more than one folder fits, this one is used:

1. the folder whose whole name is the code, in any root;
2. else one with the code within a longer name;
3. else one that only fits when leading zeros or a missing hyphen are ignored.

If that leaves one in each of several roots, the one in the root listed first is used, as long as they all sit directly in their root and are spelled the same.

Not guaranteed: which one is used in any other case, such as two in the same root, or while a root is offline; and what happens to the folder that isn't used. Currently one with the same name is skipped, and one with a longer name, such as `ABCD-123 [4K]` next to `ABCD-123`, is added as a separate movie with the whole folder name as its code.

### Metadata and artwork

- **`.nfo`**: `{code}.nfo` is read first, else another `.nfo` in the folder. With several others, which one isn't guaranteed. An `.nfo` that can't be read never replaces the metadata Javbuddy has. See [Encoding](#encoding) for files that aren't UTF-8.
- **Poster**: `poster.*`, else `folder.*`. A `poster.jpg` in landscape format is [cropped in place](#landscape-posters).
- **Fanart**: `fanart.*`.
- **Extra images**: every image in `extrafanart/`, whatever its name, ordered by name with numbers in numeric order (`fanart2` before `fanart10`).

Images can be `.jpg`, `.jpeg`, `.png`, `.webp` or `.jfif`, tried in that order (Javbuddy's own generated artwork is `.webp`).

## Actor images (`.actors/`)

A movie folder can have its own `.actors` subfolder holding cast headshots, one per actor and named after them, such as `.actors/Jane Example.jpg`. A subfolder with the actor's name (`.actors/Jane Example/photo.jpg`) works too, and the folder can also be called `actors`. The file is matched against the names Javbuddy knows the actor by, ignoring case, separators (`Jane_Example`, `Jane-Example`, `JaneExample`) and the order of first and last name (`Example Jane`). A file with exactly one of those names is preferred over these variants. Which file is used when several match equally well isn't guaranteed.

Example of a messy `.actors` folder:

```
Mei.jpg
Doe_Jane.jpg
Jane_Doe.jpg
Roe_Mary.jpg
Mary_Roe.jpg
Thumbs.db
```

- `Doe_Jane.jpg` and `Jane_Doe.jpg` both match the actor `Jane Doe`. One of them is used; which one isn't guaranteed.
- `Mei.jpg` is a single stage name and matches the actor `Mei`.
- `Thumbs.db` (a Windows Explorer thumbnail cache) isn't an image, so it's skipped.

`ActorImageCacheService` is what actually calls this: for a given actor, it searches every movie already linked to them in the DB (via `Movie.MetaActresses`, newest movie first — **not** a library-wide folder scan) and caches the first `.actors/` match it finds as WebP (thumb + full), keyed by source file size/mtime so a changed or added image gets picked up rather than serving a stale cache forever. A match that can't be converted (damaged, too large, or not a JPEG, PNG or WebP) is skipped with a warning for the next movie's, then for the portrait downloaded for the actor; but when the cached portrait was made from that file, it is kept. With the image cache disabled, the first match is served as it is, unchecked. That search runs when an actor has no cached portrait yet and once a day in the Image Cache task (System → Tasks runs it on demand); a request for a portrait that is already cached serves it as it is.

## Video, trailer, and subtitle files

- **Movie video**: recognized extensions are `.mp4`, `.mkv`, `.avi`, `.m4v`, `.wmv`, `.mov`, `.ts`, `.webm` (`MovieVersionParser.VideoExtensions`). A longer list applies to a finished *download* that Torrent sort looks at (`MediaFileTypes.ReleaseVideoExtensions`): the same ones plus `.iso`, `.m2ts` and `.flv`. In a library folder those three don't count as the movie's video, and Torrent sort says so when you sort one. Every video directly in the folder belongs to the movie, whatever its name, except a trailer (below) and Javbuddy's own unfinished repair and merge files (`.repairing.` or `.merging.` in the name). With more than one, each is a **version** of the movie, labelled with what its name has after the code (`ABCD-123-4K.mp4` is version `4K`). The main one is the version you picked, else the file named exactly `{code}.{ext}`; which one is used without either isn't guaranteed. The parts of a multi-part movie (`-pt1`, `-pt2`, `-cd1`) and a `sample.mp4` currently count as versions as well, which isn't guaranteed. Torrent sort can merge the parts of a VR video before it sorts them.
- **VR / 3D format**: read from each video file's name, never written to it. Tokens are split on Jellyfin's flag delimiters (`( ) - . _ [ ]` and spaces) after the movie's code, so a code's own number (`ABCD-180`) doesn't count. Jellyfin's 3D layouts (`3d.hsbs`, `hsbs`, `sbs`, `fsbs`, `htab`, `tab`, `ftab`, `sbs3d`, `mvc`, plus `ou`/`hou`) give `3D HSBS`, `3D SBS`, …; a VR projection (`180`/`VR180`, `360`/`VR360`, `fisheye`/`fisheye190`) wins over them, with `SBS` or `TB` when a layout is also tagged (`sbs`, `lr`, `tb`, `tab`, …; `WXYZ-059_180_sbs.mp4` → `VR180 SBS`, `WXYZ-059_fisheye_lr.mp4` → `Fisheye SBS`); a bare `VR` token gives `VR`. A bare `180` or `fisheye` tag on a 2:1 frame is `VR180 SBS` / `Fisheye SBS`. With no tag, a 2:1 (side-by-side) frame is `VR180 SBS`, else a `VR` genre gives `VR`. The format's tokens are left out of the version tag (`WXYZ-059-4K.3d.htab.mp4` is version `4K`, format `3D HTAB`). A format set by hand in Edit Metadata is kept across refreshes.
- **Trailer**: a video file whose name ends in `-trailer` (e.g. `ABCD-123-trailer.mp4` sitting alongside the real `ABCD-123.webm`) is recognized as a trailer, not a candidate for the movie's own video file — the video-file search (`MovieVersionParser.FindVideoFiles`) excludes it, and `HasTrailerFile` looks for exactly this suffix. This only sets a `HasTrailerFile` flag on the movie; the trailer file itself isn't otherwise processed.
- **Subtitles**: any file with a `.srt`, `.ass`, `.ssa`, `.vtt`, or `.sub` extension directly in the movie's folder (not in a subfolder such as `subs/`) counts as a subtitle sidecar and sets `HasSubtitleFile`. In practice every subtitle file seen in the real library is `.srt`, and it's rarely named `{code}.srt` — usually it's named after whatever transcription tool produced it (e.g. `ABCD-123.whisper large v3.en.srt`, the naming pattern for Whisper-generated subtitles). The other extensions are supported defensively, not because they've been seen in practice.
- The built-in player offers the `.srt` and `.vtt` sidecars whose name is the video's name plus an optional suffix (`ABCD-123.srt`, `ABCD-123.en.srt`) as subtitle tracks, the first on by default. The suffix is the track's label, or the language's name when it is a language code. `.ass`, `.ssa` and `.sub` are not shown in the player.
- Both `HasTrailerFile` and `HasSubtitleFile` are recomputed independently of the movie's own video file resolving successfully — a subtitle or trailer can be dropped into an already-scanned movie's folder at any time and gets picked up by the rescan's folder check (`RefreshFolderStateAsync`) without probing the video again.

## `.nfo` metadata

The `.nfo` file contains the metadata and needs to be parsed. Two dialects show up in the wild — the library has both, and the parser (`LocalNfoParser`, `Services/LocalLibrary/LocalNfoParser.cs`) handles either one, field by field, rather than assuming one fixed shape:

- **javinizer-go** (current scraper) — richer: `<sorttitle>`, `<uniqueid>`, a `<ratings><rating><value>` wrapper, `<thumb aspect="poster">`/`<fanart><thumb>` artwork URLs, a nested `<set><name>`.
- **javinizer** (the older, classic scraper — example below) — flatter: a bare `<rating>`/`<votes>` pair instead of the `<ratings>` wrapper, no `<sorttitle>`/`<uniqueid>`, usually no artwork `<thumb>` at all (poster/fanart come from `poster.jpg`/`fanart.jpg` on disk instead), a `<set>` that's flat text rather than nested, plus a few fields javinizer-go doesn't emit (`<mpaa>`, `<tag>`, `<role>` on `<actor>`) that are simply ignored.

The parser copes with both by reading whichever shape is present rather than picking a dialect up front: rating from `<ratings>/<rating>/<value>` if present, else the flat `<rating>`; poster from a `<thumb aspect="poster">` if present, else a bare `<thumb>` with no `aspect` attribute; series name from `<set>/<name>` if present, else `<set>`'s own text; release date from `<releasedate>`, falling back to `<premiered>`, falling back to just `<year>` (January 1st) if neither parses.

Example `ABCD-123.nfo` (javinizer-go dialect; URLs should only be used as a fallback — prefer the local files):

```xml
<?xml version="1.0" encoding="UTF-8"?>
<movie>
  <title>ABCD-123 An Example Title</title>
  <originaltitle>サンプルタイトル</originaltitle>
  <sorttitle>ABCD-123</sorttitle>
  <id>ABCD-123</id>
  <uniqueid type="contentid" default="true">ABCD-123</uniqueid>
  <plot>An example plot.</plot>
  <runtime>69</runtime>
  <year>2026</year>
  <releasedate>2026-01-15</releasedate>
  <premiered>2026-01-15</premiered>
  <ratings>
    <rating name="r18dev" max="10" default="true">
      <value>8</value>
    </rating>
  </ratings>
  <director>Example Director</director>
  <actor>
    <name>Jane Example</name>
    <thumb>https://example.com/actors/jane_example.jpg</thumb>
  </actor>
  <studio>Example Studio</studio>
  <maker>Example Studio</maker>
  <label>Example Label</label>
  <set>
    <name>Example Series</name>
  </set>
  <genre>Solowork</genre>
  <genre>VR</genre>
  <thumb aspect="poster">https://example.com/images/poster.jpg</thumb>
  <fanart>
    <thumb>https://example.com/images/fanart-1.jpg</thumb>
    <thumb>https://example.com/images/fanart-2.jpg</thumb>
  </fanart>
  <trailer>https://example.com/trailers/abcd-123.mp4</trailer>
</movie>
```

Note the `<trailer>` XML field above is a metadata URL from the scraper, unrelated to the `{code}-trailer.{ext}` local trailer *file* convention described above — the app doesn't currently download/use this URL, only the local sidecar file's presence is tracked.

Example `EFGH-456.nfo` (classic javinizer dialect) — note the flat `<rating>`/`<votes>` instead of a `<ratings>` wrapper, no `<sorttitle>`/`<uniqueid>`, no artwork `<thumb>` at all, and the `<mpaa>`/`<tag>`/`<actor><role>` fields javinizer-go doesn't emit:

```xml
<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<movie>
    <title>EFGH-456 Another Example Title</title>
    <originaltitle></originaltitle>
    <id>EFGH-456</id>
    <releasedate>2017-02-01</releasedate>
    <year>2017</year>
    <director>Example Director</director>
    <studio>Example Studio</studio>
    <rating></rating>
    <votes></votes>
    <plot></plot>
    <runtime>180</runtime>
    <trailer></trailer>
    <mpaa>XXX</mpaa>
    <set></set>
    <tag></tag>
    <genre>Solowork</genre>
    <genre>Schoolgirl</genre>
    <actor>
        <name>Mary Example</name>
        <thumb></thumb>
        <role>Actress</role>
    </actor>
</movie>
```

Many fields are present-but-empty here (`<rating>`, `<votes>`, `<plot>`, `<originaltitle>`, `<set>`, `<tag>`, the actor's `<thumb>`) — the parser's `El()` helper treats a whitespace-only element the same as a missing one, so these correctly come through as `null`/unset rather than empty strings.

### Encoding

An `.nfo` is read in the encoding its byte order mark (BOM) says, else the one its first line names (`<?xml version="1.0" encoding="Shift_JIS"?>`), else as UTF-8. Javbuddy doesn't guess, because saving a wrong guess would destroy the text. It leaves a file alone, and says why, when:

- it doesn't know the encoding the file names;
- the text isn't valid in that encoding, or isn't valid UTF-8 when the file names none;
- the file names another encoding, but its text looks like UTF-8. Such a file is accepted when the name is UTF-16, UTF-32, ISO-8859-1 (Latin 1) or US-ASCII: it is read as UTF-8, and the name is corrected the next time Javbuddy writes the file.

To fix such a file, save it as UTF-8 in a text editor, with `encoding="utf-8"` in its first line.

## What Javbuddy writes

Javbuddy writes `.nfo` files in three ways, all through `Services/Nfo/NfoFileWriter.cs`: as UTF-8 without a BOM, through a temporary file in the same folder that is swapped into place, so a media server scanning the folder sees the old file or the new one, never half of one. A file in another encoding becomes UTF-8, and so does the encoding its first line names. A file marked read-only is never written. Before replacing an existing `.nfo`, Javbuddy keeps the version it replaces in its database (the history on the movie's `.nfo` panel), not as a file in the media folder. Saving in that panel, and restoring an earlier version from its history, only write while the file is still the one the panel opened; if anything else changed it meanwhile, nothing is written and the panel asks you to reopen it. A push reads a file that changed meanwhile again and tries once more; if it changed yet again, it is left as it is and counts as failed. Which elements it writes is part of the [compatibility contract](compatibility.md#files-javbuddy-writes): within a major version, elements may be added but not renamed, removed or given another format.

**Creating an `.nfo`** (*Create .nfo* on a movie whose folder has none; `Services/Nfo/MovieNfoBuilder.cs`) writes `{CODE}.nfo` in the movie's folder, never over an existing file, indented with four spaces and ending in a newline, with these elements in this order, leaving out each one Javbuddy has no value for:

| Element | Value |
|---|---|
| `<?xml version="1.0" encoding="utf-8" standalone="yes"?>` | Declaration, always written. |
| `<movie>` | Root element. |
| `<title>` | The metadata title, else the movie's title, else its code. |
| `<originaltitle>` | The original (Japanese) title. |
| `<id>` | The movie code, e.g. `ABCD-123`. |
| `<plot>` | The description. |
| `<releasedate>` | Release date as `yyyy-MM-dd`. |
| `<year>` | The release date's year (written with `<releasedate>`). |
| `<runtime>` | Whole minutes: the metadata runtime, else the video file's duration rounded to a minute. |
| `<director>` | Director. |
| `<studio>` | Studio (maker). |
| `<label>` | Label. |
| `<set><name>…</name></set>` | Series, nested as javinizer-go writes it. |
| `<genre>` | One per tag linked to the movie itself, sorted alphabetically; a subtag gives two, its parent and `Parent##Child`. A movie with no linked tags gets the scraped genres instead. |
| `<actor><name>…</name></actor>` | One per linked actor, with the actor's display name, else the scraped cast names. Only `<name>`: no `<thumb>`, `<role>` or alias elements. |

**Pushing metadata into an existing `.nfo`** (`Services/Nfo/NfoFieldSync.cs` and `NfoSyncService.cs`) changes only the elements below and keeps everything else in the file (other elements, attributes, comments and whether it has an XML declaration). *Write Javbuddy metadata to .nfo* on the Movies page, the API's `.nfo` push and an actor's *Sync .nfo Files* (or merging actors) edit the file in place and keep its indentation and line endings too (a file that mixes Windows and Unix line endings gets the first line's throughout); the actor sync and merge touch only `<actor>` entries. The conflict review on the movie's `.nfo` panel instead shows the proposed file re-indented with four spaces, and saving it writes the text you accept, like a raw edit. Which elements a push touches:

- `<title>`, `<originaltitle>`, `<plot>`, `<director>`, `<label>`: the element's text is replaced; a missing or empty one is created next to related elements.
- Studio goes into whichever of `<studio>` or `<maker>` the file fills (`<studio>` when neither); release date into `<releasedate>` or `<premiered>` (as `yyyy-MM-dd`); runtime into `<runtime>`. A value that already reads the same (a `<year>`-only date matching, `120.0` minutes) isn't rewritten.
- `<year>`: a filled one is set to the release date's year; a missing or empty one is left as it is. A wrong `<year>` next to the right release date doesn't count as a difference, so it is only corrected when the push changes something else too.
- Series goes into `<set><name>` when the file nests it, or `<set>`'s own text when the file has a flat `<set>`; a file with no `<set>` gets the nested form.
- Genres: the `<genre>` elements are replaced by the movie's tags (as above, but never the scraped fallback: a movie with no tags leaves them alone), at the position of the first existing one (in a file that has none, before the first `<actor>`, else after the last element).
- Actors (not by the API's `POST /movies/{id}/nfo/sync`, which writes the fields above only): each linked actor's `<actor>` entry has its `<name>` set to the actor's display name, and duplicate entries for the same actor are merged into one, which keeps its own children and takes a `<thumb>`, `<role>` or `<type>` it lacks from the duplicates (their other children are dropped with them). When a movie is pushed (*Write Javbuddy metadata to .nfo* on the Movies page, the API's `POST /nfo/push`, or the conflict review), a linked actor with no entry gets `<actor><name>…</name></actor>` appended; an actor's *Sync .nfo Files*, which renames that actor across their movies, only changes files that already have an entry for them. Entries for people not linked in Javbuddy are left alone, with one exception when a movie is pushed: if the movie has exactly one linked actor (not counting unidentified performers) and the file exactly one `<actor>` entry, that entry counts as that actor even if no name or alias matches, and its `<name>` is replaced. The rest of the entry (such as `<thumb>`, `<altname>` and `<role>`) stays, even if it belonged to someone else. *Sync .nfo Files* and merging actors only change entries that match one of the actor's names or aliases (for a merge, also those of the actor merged away).
- A field Javbuddy has no value for is never touched or emptied.

**Automatically**, Javbuddy pushes only when **Resolve .nfo drift automatically** (**Settings > Metadata > Local Library**, `Nfo__AutoResolveDrift`) isn't **Never**, its default. It is then the same push as *Write Javbuddy metadata to .nfo*, in the background and a few seconds after the last change to the movie. With **On import** it follows a sort, adding a movie whose files are there, a movie's Rescan or a library rescan that took the movie's metadata from the `.nfo`; with **Always** also any change that leaves the file behind, and a library rescan catches up on what was missed (an actor renamed, a share that was offline). Only a file whose every difference comes from Javbuddy ("Javbuddy changed") is written. **On import** writes only actor names, genres and runtime, and ratings are never written. Once any field was edited outside Javbuddy, or left different from Javbuddy in the conflict review, the whole file waits for you, even if Javbuddy has no value for that field. Pushing it yourself or importing the file settles that. A value in the file that never came from Javbuddy isn't replaced automatically either. An import that couldn't be written back yet, because Javbuddy was stopped or the file couldn't be written, is tried again by the next library rescan. The replaced version goes into the movie's `.nfo` history. Automatic writes only push versions out of it that were written automatically too, never the original or one you saved.

**Editing the raw `.nfo`** on the movie's `.nfo` panel writes exactly the text you saved, except that a first line naming another encoding names UTF-8 afterwards.

### Landscape posters

Javbuddy overwrites a movie's `poster.jpg` with a portrait crop when it is in landscape format (more than 1.05 times as wide as it is high), as a scan of the whole cover is. **It doesn't ask first and doesn't keep the original**, and there is no setting to turn it off. This happens when:

- you use **Rescan** on the movie's page, or the movie is rescanned through the API or the MCP server (`rescan_movie`);
- Torrent sort has moved the movie into the library.

The Library Rescan task doesn't do it. The crop keeps the right-hand 47% of the image, where the front cover is; an image that is at most 1.2 times as wide as it is high is cropped around its middle to 2:3 instead. The result is saved as a JPEG. A poster that is already in portrait format or square isn't changed, and neither are a poster with another name or extension (such as `folder.jpg` or `poster.png`), `fanart.*` and the images in `extrafanart/`. To keep the whole cover, store a copy of it under another name, such as `fanart.jpg`.
