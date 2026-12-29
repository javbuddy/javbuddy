# Third-party notices

Javbuddy itself is released under the [MIT License](LICENSE). The Docker image also contains software from other projects under their own licenses, listed here with where to get the source. This file is copied into the image at `/usr/share/licenses/javbuddy/THIRD-PARTY-NOTICES.md`.

The license texts and copyright files of the bundled components are in the image under `/usr/share/licenses/` (one folder per component, NuGet package or distro package). NuGet packages that ship no license file get the text from their source repository, kept under [`licenses/`](https://github.com/javbuddy/javbuddy/tree/main/licenses). The GPL and LGPL texts they refer to are in `/usr/share/common-licenses/`. Where a license is stated below, it comes from the package's own metadata or copyright file, not from this document's author; if the two ever disagree, the files in the image win.

The image's `org.opencontainers.image.licenses` label is `MIT AND LGPL-2.1-or-later AND GPL-2.0-only AND LicenseRef-Third-Party-Notices`: Javbuddy's MIT code, FFmpeg, BusyBox, and `LicenseRef-Third-Party-Notices`, which stands for the other components and licenses listed in this file.

- [FFmpeg](#ffmpeg) (LGPL-2.1-or-later)
- [BusyBox](#busybox) (GPL-2.0-only)
- [Native libraries from Ubuntu packages](#native-libraries-from-ubuntu-packages)
- [Native libraries from NuGet packages](#native-libraries-from-nuget-packages)
- [.NET libraries (NuGet)](#net-libraries-nuget)
- [Web assets](#web-assets)
- [Studio logos](#studio-logos) (not under any license listed here)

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

This software is based in part on the work of the Independent JPEG Group: FFmpeg contains three files taken from libjpeg (`jfdctfst.c`, `jfdctint_template.c` and `jrevdct.c` in `libavcodec`), which Javbuddy doesn't change.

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

The `ldd` closure of `libmediainfo.so`, `libSkiaSharp.so`, `ffmpeg` and `ffprobe` is copied in at build time, except for the libraries the base image already has (such as `libc6`, `libssl3t64` and `libzstd1`), so the exact list follows the distro's versions at build time. On Ubuntu 26.04 (both amd64 and arm64, as the image build log lists them) the owning packages are: `libgnutls30t64`, `libnettle8t64`, `libhogweed6t64`, `libgmp10` (LGPL-2.1+/LGPL-3+, some dual-licensed with GPL-2+), `libp11-kit0`, `libtasn1-6`, `libidn2-0`, `libunistring5`, `libnghttp2-14`, `libssh2-1t64`, `librtmp1`, `libpsl5t64`, `libbrotli1`, `libbz2-1.0`, `libldap2`, `libsasl2-2`, `libgssapi-krb5-2` with `libkrb5-3`, `libk5crypto3`, `libkrb5support0`, `libkeyutils1` and `libcom-err2`, `libfreetype6`, `libpng16-16t64`, `libexpat1`, `libffi8` and `libsharpyuv0` (part of libwebp). Each owning package's copyright file is in `/usr/share/licenses/<package>/copyright` (the packages are found by the files they own, so the folder names are the installed package names), as is that of `fontconfig-config`, which provides fontconfig's configuration in `/etc/fonts`. The LGPL components are separate shared libraries, not part of Javbuddy's own code.

## Native libraries from NuGet packages

| Component | Files in the image | License | Source of the license information |
|---|---|---|---|
| MediaInfoLib 26.10 (`MediaInfo.Core.Native` 26.10.0) | `libmediainfo.so` | BSD-2-Clause, Copyright (c) 2002-2026 MediaArea.net SARL | The package's `.nuspec` summary; <https://github.com/MediaArea/MediaInfoLib/blob/master/LICENSE>, in the image at `/usr/share/licenses/mediainfo.core.native/`. The code of other projects compiled into it (Brian Gladman's AES, SHA and HMAC, {fmt}, TinyXML-2 and others) is listed with its notices in `THIRD-PARTY-NOTICES.MediaInfoLib.txt` there |
| ZenLib (`libzen.so.0`, same package) | `libzen.so.0` | zlib license, Copyright (c) 2002-2025 MediaArea.net SARL | ZenLib's `License.txt`, <https://github.com/MediaArea/ZenLib>, in the image at `/usr/share/licenses/mediainfo.core.native/` |
| MediaInfo.Wrapper.Core 26.10.0 | `MediaInfo.Wrapper.Core.dll` | BSD-2-Clause, Copyright © 2017-2026 Yaroslav Tatarenko | `.nuspec` license expression; the package's `LICENSE`, in the image at `/usr/share/licenses/mediainfo.wrapper.core/` |
| SkiaSharp 4.159.0 (`SkiaSharp.NativeAssets.Linux`) | `libSkiaSharp.so`, `SkiaSharp.dll` | MIT, © Microsoft Corporation. It bundles Skia, HarfBuzz, FreeType, libpng, expat, zlib and others under their own licenses | `.nuspec` license expression; the package's `LICENSE.txt` and `THIRD-PARTY-NOTICES.txt` are in the image at `/usr/share/licenses/skiasharp.nativeassets.linux/` |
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
| Bootstrap 5.3.3, `wwwroot/lib/bootstrap/dist/css/bootstrap.min.css` | MIT, Copyright 2011-2024 The Bootstrap Authors | The banner at the top of the file; the license text is in the image at `/usr/share/licenses/bootstrap/` |
| Monaco Editor 0.55.1 (the JavaScript bundled with `BlazorMonaco` 3.5.0, served under `/_content/BlazorMonaco/`) | MIT, Copyright (c) Microsoft Corporation | The "Released under the MIT license" headers of its files; BlazorMonaco's `.nuspec` license. Its license and third-party notices are in the image at `/usr/share/licenses/blazormonaco/` |
| Scalar API Reference (the JavaScript and CSS embedded in `Scalar.AspNetCore` 3.5.1 and served by Javbuddy at `/api/docs`, not loaded from a CDN) | MIT, Copyright (c) Scalar. The bundle includes Vue 3.5.47, Tailwind CSS 4.3.5, pbkit 0.0.72 (Apache-2.0) and other npm packages under their own (MIT and similar) licenses | The bundle's license banners; `Scalar.AspNetCore`'s `.nuspec` license; <https://github.com/scalar/scalar>. The texts for Scalar, Vue, Tailwind CSS and pbkit are in the image at `/usr/share/licenses/scalar.aspnetcore/`; Scalar publishes no list of the other packages |
| Codicon icon font, embedded in Monaco's `editor.main.css` | Creative Commons Attribution 4.0 International (CC-BY-4.0) for the font; MIT for its code. Copyright (c) Microsoft Corporation | The `LICENSE` and `README.md` of <https://github.com/microsoft/vscode-codicons>; both license texts are in the image at `/usr/share/licenses/blazormonaco/` |

Javbuddy vendors no other web fonts or third-party scripts; the interface uses the visitor's system fonts, and `wwwroot/js/app-shell.js` and `wwwroot/js/circuit-connection.js` are Javbuddy's own.

## Studio logos

The logos in `Javbuddy/wwwroot/studio-logos/` (`/app/wwwroot/studio-logos/` in the image) belong to the studios and are trademarks of their respective owners. Javbuddy shows them only to identify each studio on the Discover page. It is not affiliated with or endorsed by any of the studios.

They are **not** covered by Javbuddy's MIT License or by any other license in this file. No permission from the studios is on record, and Javbuddy can't grant you any rights to them. If you redistribute Javbuddy, decide for yourself whether to include them.

**Removal on request:** if you own one of these logos and want it removed, [open an issue](https://github.com/javbuddy/javbuddy/issues) and it will be removed.

The sources below were opened and compared with the bundled files on 2026-12-28; a studio may have changed its site since.

| File | Studio | Source | Bundled copy |
|---|---|---|---|
| `attackers.png` | Attackers | [file](https://cdn.up-timely.com/image/15/site_design/base/logo_image/PYOm4S3qP5RvzUzJsu8oGttaYT6TdkCPl4OlUj4W.png) used on <https://attackers.net> | Scaled down, margin and white background added |
| `befree.png` | BeFree | [file](https://cdn.up-timely.com/image/13/site_design/base/logo_image/h4PInmUOcLNfZJAiWOSE8lbnFy1c15azesf9Mp7E.gif) used on <https://befreebe.com> | Converted from GIF |
| `chijoheaven.png` | Chijo Heaven | [file](https://cdn.up-timely.com/image/7/site_design/base/logo_image/c5FTMR4xrqEAvHjSEjtcZARqSmpw2oonc8HGoWs2.png) used on <https://bi-av.com> | Margin and dark background added |
| `das.png` | Das! | [file](https://cdn.up-timely.com/image/17/site_design/base/logo_image/QQkWhXICzqqyeeQA5yqczbMmNoHRsStlTbvX02HJ.jpg) used on <https://dasdas.jp> | Converted from JPEG |
| `deeps.png` | Deep's | [file](https://deeps.net/img/common/logo.svg) used on <https://deeps.net> | Same artwork, as a PNG instead of SVG |
| `ebody.png` | E-BODY | [file](https://cdn.up-timely.com/image/6/site_design/base/logo_image/411Drwym11l7sTHwe22Vn70WQcM1aQapfRDsGL7F.png) used on <https://av-e-body.com> | Scaled down |
| `fitch.png` | Fitch | [file](https://cdn.up-timely.com/image/12/site_design/base/logo_image/jCFXRA4RmpNkl01XKzCjX4wVeQK27ivsyvMaNwq2.png) used on <https://fitch-av.com> | Same pixels, saved again as PNG |
| `hajimekikaku.png` | Hajime Kikaku | [file](https://cdn.up-timely.com/image/28/site_design/base/logo_image/d2Bfj1fF8wUhZC7mCo4Ul6qxjvIkDUNrnKGWgf0z.png) used on <https://hajimekikaku.com> | Same pixels, saved again as PNG |
| `hhh.png` | HHH Group | [file](https://cdn.up-timely.com/image/29/site_design/base/logo_image/oV67NItRHabirg3sAM6H0sHA1zikjsF5N2xu4KWy.png) used on <https://hhh-av.com> | Margin and white background added |
| `honnaka.png` | Honnaka | [file](https://cdn.up-timely.com/image/25/site_design/base/logo_image/MTbIeAhJDw6XIrhHyXhmQkVaVlTdS4xs1GVZ2ulz.png) used on <https://honnaka.jp> | Same pixels, saved again as PNG |
| `ideapocket.png` | Idea Pocket | [file](https://cdn.up-timely.com/image/4/site_design/base/logo_image/g3mwbZSWpdR7apWDpXfPjTVw9zaHJ575QRPXd6AS.png) used on <https://ideapocket.com> | Unchanged |
| `kawaii.png` | kawaii | [file](https://cdn.up-timely.com/image/32/site_design/base/logo_image/xXVXwl8XDs7BXXmCuJidKQttQ67jyuVvQsEPGFWO.png) used on <https://kawaiikawaii.jp> | Unchanged |
| `madonna.png` | Madonna | [file](https://cdn.up-timely.com/image/10/site_design/base/logo_image/rOklPBXG9NV3NAnNhhRki0Mf21gj7QD1NEjoSBrE.png) used on <https://madonna-av.com> | Margin and dark background added |
| `mkolabo.png` | M Girls' Lab | [file](https://cdn.up-timely.com/image/16/site_design/base/logo_image/agm4a2ESultyKGcW2F3tWNjLS0VTjbjzXuueyhai.png) used on <https://mko-labo.net> | Margin and dark background added |
| `moodyz.png` | MOODYZ | [MOODYZ_logo.png](https://commons.wikimedia.org/wiki/File:MOODYZ_logo.png) on Wikimedia Commons, whose page names MOODYZ as source and author, and tags the logo as public domain (too simple for copyright) but trademarked | Unchanged |
| `muku.png` | Muku | [file](https://cdn.up-timely.com/image/14/site_design/base/logo_image/ZUielyfdzvTlyhwzryoqjI32VJkkvDwc5lP0DIFZ.png) used on <https://muku.tv> | Scaled down, margin and white background added |
| `mvg.png` | M's Video Group | [file](https://cdn.up-timely.com/image/18/site_design/base/logo_image/wGCQpuri3a3j8KQiomRH9mjNHKKgbS22OBoOcPaN.png) used on <https://mvg.jp> | Same pixels, saved again as PNG |
| `oppai.png` | OPPAI | [file](https://cdn.up-timely.com/image/20/site_design/base/logo_image/L3WuQ3dmjEgvcCtfl6ZWiJDC6RU42TEOilvIajun.png) used on <https://oppai-av.com> | Same pixels, saved again as PNG |
| `premium.png` | PREMIUM | [file](https://cdn.up-timely.com/image/8/site_design/base/logo_image/F59I1xFYE2IeMt0OLIgpxH3biYHFZ2RvWfjdMGUj.png) used on <https://premium-beauty.com> | Same pixels, saved again as PNG |
| `rookie.png` | ROOKIE | [file](https://cdn.up-timely.com/image/26/site_design/base/logo_image/TtyAKuPvgHN4b0BJzl8O7bWNQSlDAnkXijOKSFFL.png) used on <https://rookie-av.jp> | Same pixels, saved again as PNG |
| `s1.png` | S1 NO.1 STYLE | [file](https://cdn.up-timely.com/image/2/site_design/base/logo_image/Z9ZZskoDQRlTE4UBVQKiEvxlrU1h9tSRW4TIYP96.png) used on <https://s1s1s1.com> | Unchanged |
| `sod.png` | SOD Create | [file](https://www.sod.co.jp/static/information/images/logo.png) used on <https://www.sod.co.jp> | Margin and white background added |
| `tameikegoro.png` | Tameike Goro | [file](https://cdn.up-timely.com/image/11/site_design/base/logo_image/Z4auZhghS8niLWfJCgXTKsPKi5ImJXWHc5bZRN2u.jpg) used on <https://tameikegoro.jp> | Converted from JPEG and scaled down |
| `wanz.png` | WANZ FACTORY | [file](https://cdn.up-timely.com/image/31/site_design/base/logo_image/f7q28pRKxBOEtdNdEj2dNcdWXW7gtVjq2LYtolvC.png) used on <https://wanz-factory.com> | Margin and white background added |
