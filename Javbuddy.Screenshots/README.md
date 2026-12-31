# Screenshots

Takes every picture in `docs/assets/`, in the light and in the dark theme, of a made-up demo library. Run it by hand from the repo root before a release:

```bash
dotnet run --project Javbuddy.Screenshots
```

It needs `ffmpeg` on the `PATH`. The first run also makes the demo movies' videos and downloads Playwright's Chromium, and takes longer.

| Option | Meaning |
| --- | --- |
| `--only movies,tasks` | Only these pictures, named like their files, without `-dark`. |
| `--output <folder>` | Where the pictures go, `docs/assets` by default. |
| `--work <folder>` | Where the demo library and everything else it writes goes, `.scratch/screenshots` by default. Its videos are used again by the next run; delete the folder to have them made anew. |

`name.png` is the light picture and `name-dark.png` the dark one. What looks the same in both themes, such as the full-window player or the cards of Wrapped, has only `name.png`.

A run also writes `docs/screenshots-light.md`, which is `docs/screenshots.md` with the light pictures.

## How it works

1. `DemoLibrary` writes the movies in `DemoData` to disk, with `.nfo` files, covers drawn by `DemoArt` and videos made by `DemoVideos`.
2. The app starts with an empty database, and its own library scan imports them. `DemoSeeder` adds what a scan can't know: scenes, watch history, wanted movies, downloads.
3. `Shots` opens each page and brings it into the state to show. `ScreenshotBrowser` sets the theme through the `ls-theme` cookie and takes the picture.

Javinizer-go, Prowlarr, qBittorrent and Jellyfin are the E2E tests' fakes (`DemoServices`), and the browser is kept from reaching anything but the app. Nothing here may come from a real library: movies, people, covers, indexers and addresses are all made up.

Dates count back from today, so the pages look much the same whenever you run it. Wrapped is of last year, the last one that is whole. Look through the pictures and the text of `docs/screenshots.md` afterwards all the same.

## Adding a picture

Add a `TakeAsync` call to `Shots`, run with `--only` and its name, and put it into `docs/screenshots.md` like the others, with its `-dark` picture.
