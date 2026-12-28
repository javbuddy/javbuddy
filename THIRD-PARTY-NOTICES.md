# Third-party notices

Javbuddy itself is released under the [MIT License](LICENSE). The Docker image also contains software from other projects under their own licenses, listed here with where to get the source. This file is copied into the image at `/usr/share/licenses/javbuddy/THIRD-PARTY-NOTICES.md`.

The license texts and copyright files of the bundled components are in the image under `/usr/share/licenses/` (one folder per component or distro package). The GPL and LGPL texts they refer to are in `/usr/share/common-licenses/`. Where a license is stated below, it comes from the package's own metadata or copyright file, not from this document's author; if the two ever disagree, the files in the image win.

The image's `org.opencontainers.image.licenses` label is `MIT AND LGPL-2.1-or-later AND GPL-2.0-only AND LicenseRef-Third-Party-Notices`: Javbuddy's MIT code, FFmpeg, BusyBox, and `LicenseRef-Third-Party-Notices`, which stands for the other components and licenses listed in this file.

- [FFmpeg](#ffmpeg) (LGPL-2.1-or-later)
- [BusyBox](#busybox) (GPL-2.0-only)
- [Native libraries from Ubuntu packages](#native-libraries-from-ubuntu-packages)
- [Native libraries from NuGet packages](#native-libraries-from-nuget-packages)
- [.NET libraries (NuGet)](#net-libraries-nuget)
- [Web assets](#web-assets)

## FFmpeg

`/usr/local/bin/ffmpeg` and `/usr/local/bin/ffprobe` are built in the `Dockerfile` from the unmodified upstream release tarball:

- Source: <https://ffmpeg.org/releases/ffmpeg-9.1.tar.xz> (SHA-256 `1a4d394ae63d190a526cd052eb4415c156b5c5e2df37efab41a7de0b8fde2433`)
- License: **LGPL-2.1-or-later**. The build passes neither `--enable-gpl` nor `--enable-nonfree`, so none of FFmpeg's optional GPL parts are compiled in. FFmpeg's `LICENSE.md`, `COPYING.LGPLv2.1` and `COPYING.LGPLv3` are in the image at `/usr/share/licenses/ffmpeg/`.
- Configure line, as in the `Dockerfile`:

  ```
  ./configure --prefix=/out --disable-doc --disable-debug --disable-ffplay --disable-network \
      --disable-autodetect --disable-hwaccels --disable-devices \
      --disable-encoders --enable-encoder=libwebp,libsvtav1,wrapped_avframe,pcm_s16le \
      --disable-muxers --enable-muxer=mp4,ipod,mov,matroska,webm,avi,mpegts,asf,null,image2,webp \
      --disable-protocols --enable-protocol=file,pipe \
      --enable-libwebp --enable-libsvtav1 --enable-libdav1d --enable-zlib \
      --disable-shared --enable-static
  ```

FFmpeg's own libraries are linked statically into the two executables, as the LGPL permits. To rebuild them with a modified FFmpeg, change `FFMPEG_VERSION` and `FFMPEG_SHA256` (or patch the source in the `ffmpeg` stage) in the [`Dockerfile`](Dockerfile) and build the image. FFmpeg is a trademark of Fabrice Bellard; Javbuddy is not affiliated with or endorsed by the FFmpeg project.

FFmpeg links dynamically against these Ubuntu libraries (see the next section): `libwebp` (BSD-3-Clause), `libdav1d` (BSD-2-Clause) and `libsvtav1enc` (SVT-AV1: BSD-3-Clause-Clear together with the Alliance for Open Media patent license). It also links against `libz` (zlib license) from the base image, whose copyright file is at `/usr/share/doc/zlib1g/copyright`.

## BusyBox

`/usr/bin/busybox` (and the applet links beside it) is Ubuntu's `busybox-static` package, copied unmodified into the image. It provides the `sh` that runs `docker-entrypoint.sh`, the `wget` used by the container `HEALTHCHECK`, and a shell for `docker exec`.

- License: **GPL-2.0-only**. Its copyright file is at `/usr/share/licenses/busybox-static/copyright` and the license text at `/usr/share/common-licenses/GPL-2`.
- Source: the Ubuntu source package `busybox` of the release the image is built on (Ubuntu 26.04, "resolute"), at <https://launchpad.net/ubuntu/+source/busybox>, or `apt-get source busybox` on that release. The upstream project is <https://busybox.net/>. `busybox | head -n 1` inside the container prints the upstream version (the exact Ubuntu package version is the one current when the image was built; the image's SBOM attestation lists it).
- Javbuddy does not modify BusyBox and does not link to it; the application only runs it as a separate program.

## Native libraries from Ubuntu packages

The `native-libs` stage of the `Dockerfile` installs these packages with `apt` and copies them, plus every shared library they and the NuGet native libraries depend on, into the image. The chiseled base image does not carry their copyright files, so the `Dockerfile` copies each package's `/usr/share/doc/<package>/copyright` to `/usr/share/licenses/<package>/copyright`. Source for each is available from Ubuntu (`apt-get source <package>`, or <https://launchpad.net/ubuntu/+source/>).

| Package | Used by | License (per the Debian copyright file) |
|---|---|---|
| `libwebp7` | FFmpeg (WebP stills) | BSD-3-Clause (and Apache-2.0 for some files) |
| `libdav1d7` | FFmpeg (AV1 decoding) | BSD-2-Clause |
| `libsvtav1enc2` | FFmpeg (AV1 clips) | BSD-3-Clause-Clear plus the AOM patent license; some files BSD-2/3-Clause, MIT, ISC, LGPL-2.1+ |
| `libfontconfig1` | SkiaSharp | Keith Packard's permissive MIT-style license |
| `libcurl3-gnutls` (installed as `libcurl3t64-gnutls`), `libmms0` | MediaInfo (reading network streams) | curl license; LGPL-2+ |
| the closure of the above (`ldd`) | all of the above | see the table below |

The `ldd` closure of `libmediainfo.so`, `libSkiaSharp.so`, `ffmpeg` and `ffprobe` is copied in at build time, so the exact list follows the distro's versions at build time. On Ubuntu 26.04 (both amd64 and arm64, as the image build log lists them) the owning packages are: `libgnutls30t64`, `libnettle8t64`, `libhogweed6t64`, `libgmp10` (LGPL-2.1+/LGPL-3+, some dual-licensed with GPL-2+), `libp11-kit0`, `libtasn1-6`, `libidn2-0`, `libunistring5`, `libnghttp2-14`, `libssh2-1t64`, `librtmp1`, `libpsl5t64`, `libbrotli1`, `libzstd1`, `libbz2-1.0`, `libldap2`, `libsasl2-2`, `libgssapi-krb5-2` with `libkrb5-3`, `libk5crypto3`, `libkrb5support0`, `libkeyutils1` and `libcom-err2`, `libssl3t64`, `libfreetype6`, `libpng16-16t64`, `libexpat1`, `libffi8`, `libsharpyuv0` (part of libwebp) and `libc6` (a glibc library outside the base image's set). Each owning package's copyright file is in `/usr/share/licenses/<package>/copyright` (the packages are found by the files they own, so the folder names are the installed package names), as is that of `fontconfig-config`, which provides fontconfig's configuration in `/etc/fonts`. The LGPL components are separate shared libraries, not part of Javbuddy's own code.

## Native libraries from NuGet packages

| Component | Files in the image | License | Source of the license information |
|---|---|---|---|
| MediaInfoLib 26.10 (`MediaInfo.Core.Native` 26.10.0) | `libmediainfo.so` | BSD-2-Clause, Copyright (c) 2002-2026 MediaArea.net SARL | The package's `.nuspec` summary; <https://github.com/MediaArea/MediaInfoLib/blob/master/LICENSE> |
| ZenLib (`libzen.so.0`, same package) | `libzen.so.0` | zlib license, Copyright (c) 2002-2025 MediaArea.net SARL | ZenLib's `License.txt`, <https://github.com/MediaArea/ZenLib> |
| MediaInfo.Wrapper.Core 26.10.0 | `MediaInfo.Wrapper.Core.dll` | BSD-2-Clause, Copyright © 2017-2026 Yaroslav Tatarenko | `.nuspec` license expression |
| SkiaSharp 4.159.0 (`SkiaSharp.NativeAssets.Linux`) | `libSkiaSharp.so`, `SkiaSharp.dll` | MIT, © Microsoft Corporation. It bundles Skia, HarfBuzz, FreeType, libpng, expat, zlib and others under their own licenses | `.nuspec` license expression; the package's `LICENSE.txt` and `THIRD-PARTY-NOTICES.txt` are in the image at `/usr/share/licenses/skiasharp/` |
| SQLite 3.53.4 (`SQLite` package) | `libe_sqlite3.so` | Public domain | The package's `LICENSE.txt`, in the image at `/usr/share/licenses/sqlite/` |

## .NET libraries (NuGet)

Javbuddy's runtime NuGet dependencies, with the license each package declares in its `.nuspec`. (Test and benchmark packages are not part of the image. `Microsoft.EntityFrameworkCore.Design` and its tooling dependencies are design-time only and are not published.)

| License | Packages |
|---|---|
| MIT | `BlazorMonaco`, `Microsoft.AspNetCore.App.Internal.Assets` (Blazor's framework scripts), `Microsoft.AspNetCore.OpenApi`, `Microsoft.Data.Sqlite.Core`, `Microsoft.EntityFrameworkCore` (`.Abstractions`, `.Relational`, `.Sqlite`, `.Sqlite.Core`), `Microsoft.Extensions.AI.Abstractions`, `Microsoft.Extensions.DependencyModel`, `Microsoft.OpenApi`, `Scalar.AspNetCore`, `SkiaSharp` |
| Apache-2.0 | `ModelContextProtocol`, `ModelContextProtocol.Core`, `ModelContextProtocol.AspNetCore`, the `OpenTelemetry.*` packages (`OpenTelemetry`, `.Api`, `.Api.ProviderBuilderExtensions`, `.Extensions.Hosting`, `.Exporter.OpenTelemetryProtocol`, `.Exporter.Prometheus.AspNetCore`, `.Instrumentation.AspNetCore`, `.Instrumentation.EntityFrameworkCore`, `.Instrumentation.Http`, `.Instrumentation.Process`, `.Instrumentation.Runtime`), `SQLitePCLRaw.*` |
| PostgreSQL License | `Npgsql`, `Npgsql.EntityFrameworkCore.PostgreSQL` |
| BSD-2-Clause | `MediaInfo.Wrapper.Core` |

The .NET runtime and ASP.NET Core come from Microsoft's `mcr.microsoft.com/dotnet/aspnet` base image (MIT; see <https://github.com/dotnet/runtime/blob/main/LICENSE.TXT>), and the base image's own distro packages carry their copyright files in the usual place.

## Web assets

| Asset | License | Source of the license information |
|---|---|---|
| Bootstrap 5.3.3, `wwwroot/lib/bootstrap/dist/css/bootstrap.min.css` | MIT, Copyright 2011-2024 The Bootstrap Authors | The banner at the top of the file |
| Monaco Editor 0.55.1 (the JavaScript bundled with `BlazorMonaco` 3.5.0, served under `/_content/BlazorMonaco/`) | MIT, Copyright (c) Microsoft Corporation | The "Released under the MIT license" headers of its files; BlazorMonaco's `.nuspec` license |
| Scalar API Reference (the JavaScript and CSS embedded in `Scalar.AspNetCore` 3.5.1 and served by Javbuddy at `/api/docs`, not loaded from a CDN) | MIT, Copyright (c) Scalar. The bundle includes Vue, Tailwind CSS and other npm packages under their own (MIT and similar) licenses | The bundle's `@license MIT` banners; `Scalar.AspNetCore`'s `.nuspec` license; <https://github.com/scalar/scalar> |
| Codicon icon font, embedded in Monaco's `editor.main.css` | Creative Commons Attribution 4.0 International (CC-BY-4.0) for the font; MIT for its code. Copyright (c) Microsoft Corporation | The `LICENSE` and `README.md` of <https://github.com/microsoft/vscode-codicons> |

Javbuddy vendors no other web fonts or third-party scripts; the interface uses the visitor's system fonts, and `wwwroot/js/app-shell.js` and `wwwroot/js/circuit-connection.js` are Javbuddy's own. The studio logos in `Javbuddy/wwwroot/studio-logos/` are trademarks of their respective owners and are not covered by any of the licenses above.
