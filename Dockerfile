# Minimal ffmpeg/ffprobe built from the pinned upstream release tarball. Javbuddy needs to decode
# anything (all decoders, demuxers and filters stay), encode WebP stills and AV1 clips, remux with
# stream copy, and run the null muxer for scene detection (which needs wrapped_avframe/pcm_s16le).
# Encoders, muxers and protocols are cut to that, so the result is a fraction of the size of a
# full-featured static build. libwebp/libsvtav1/libdav1d are linked dynamically against the distro's
# libraries, which the final stage installs (so their security fixes arrive via apt). zlib (in the
# final base image) has to be enabled by name because of --disable-autodetect: without it there is no
# PNG decoder, so a PNG cover's size stays unknown and no remux that copies the cover works.
# The ipod muxer is the one ffmpeg picks for .m4v files. Bump by updating FFMPEG_VERSION and
# FFMPEG_SHA256 (the sha256 of ffmpeg-<version>.tar.xz).
FROM mcr.microsoft.com/dotnet/sdk:11.0-resolute AS ffmpeg
ARG FFMPEG_VERSION=9.1
ARG FFMPEG_SHA256=1a4d394ae63d190a526cd052eb4415c156b5c5e2df37efab41a7de0b8fde2433
WORKDIR /src
# Unpinned apt packages: the base image tag floats, and exact distro versions disappear from the archive.
# hadolint ignore=DL3008
RUN apt-get update \
    && DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends \
        ca-certificates curl xz-utils build-essential nasm pkg-config \
        libwebp-dev libsvtav1enc-dev libdav1d-dev zlib1g-dev \
    && rm -rf /var/lib/apt/lists/* \
    && curl -fsSL -o ffmpeg.tar.xz "https://ffmpeg.org/releases/ffmpeg-${FFMPEG_VERSION}.tar.xz" \
    && echo "${FFMPEG_SHA256}  ffmpeg.tar.xz" > ffmpeg.tar.xz.sha256 \
    && sha256sum -c ffmpeg.tar.xz.sha256 \
    && tar -xJf ffmpeg.tar.xz --strip-components=1
RUN ./configure --prefix=/out --disable-doc --disable-debug --disable-ffplay --disable-network \
        --disable-autodetect --disable-hwaccels --disable-devices \
        --disable-encoders --enable-encoder=libwebp,libsvtav1,wrapped_avframe,pcm_s16le \
        --disable-muxers --enable-muxer=mp4,ipod,mov,matroska,webm,avi,mpegts,asf,null,image2,webp \
        --disable-protocols --enable-protocol=file,pipe \
        --enable-libwebp --enable-libsvtav1 --enable-libdav1d --enable-zlib \
        --disable-shared --enable-static \
    && make -j"$(nproc)" \
    && make install \
    && strip /out/bin/ffmpeg /out/bin/ffprobe \
    && mkdir -p /out/licenses \
    && cp LICENSE.md COPYING.LGPLv2.1 COPYING.LGPLv3 /out/licenses/


FROM mcr.microsoft.com/dotnet/sdk:11.0-resolute AS build
# Set by BuildKit to the platform being built (amd64 or arm64). Each architecture is built natively
# (CI uses a runner per platform), so the SDK here already matches it; only the RID needs mapping.
ARG TARGETARCH
WORKDIR /src

COPY Directory.Build.props Directory.Packages.props ./
COPY Javbuddy/Javbuddy.csproj Javbuddy/packages.lock.json Javbuddy/
# Fails when packages.lock.json doesn't match the project (see CONTRIBUTING.md, "Package lock file"). No -r:
# it would replace the project's RuntimeIdentifiers with one, which no longer matches the lock file.
RUN dotnet restore Javbuddy/Javbuddy.csproj --locked-mode

COPY . .
# SOURCE_REVISION is the commit being built, which System > Status shows after the version; .git isn't in the
# build context, so without it the version has no commit.
ARG SOURCE_REVISION=
# The chmod makes the files readable for any `user:` and writable only for their owner, root in the final
# image, whatever modes the checkout and the NuGet packages have.
RUN case "$TARGETARCH" in amd64) rid=linux-x64 ;; arm64) rid=linux-arm64 ;; *) echo "unsupported TARGETARCH: $TARGETARCH" >&2; exit 1 ;; esac \
    && dotnet publish Javbuddy/Javbuddy.csproj -c Release -r "$rid" --self-contained false --no-restore -p:SourceRevisionId="$SOURCE_REVISION" -o /app/publish \
    && chmod -R u=rwX,go=rX /app/publish

# The license files that the published NuGet packages ship, one folder per package. THIRD-PARTY-LICENSES.txt has the
# texts of those that ship none. (blazor.web.js is published as a web file, so Javbuddy.deps.json doesn't list its package.)
# hadolint ignore=DL3003,DL4006
RUN cd "$(dotnet nuget locals global-packages -l | sed 's/^global-packages: //')" \
    && { sed -n 's/^ *"path": "\([^"]*\)".*/\1/p' /app/publish/Javbuddy.deps.json; ls -d microsoft.aspnetcore.app.internal.assets/*; } \
    | while read -r package; do \
        find "$package" -maxdepth 1 -type f \( -iname 'license*' -o -iname 'copying*' -o -iname 'notice*' -o -iname 'third*party*notices*' \) \
            -exec install -D -m 644 -t "/licenses/${package%/*}" {} + || exit 1; \
    done \
    && test -d /licenses/skiasharp


# The image Javbuddy runs on. chiseled-extra: distroless (no shell, apt or root-owned writable dirs) with ICU and
# tzdata, so culture handling and TZ keep working. Its own packages (glibc, OpenSSL, libstdc++, ...) have no apt to
# update them: their security fixes arrive when Microsoft rebuilds it. image-scan.yml reads its name from this line.
FROM mcr.microsoft.com/dotnet/aspnet:11.0-resolute-chiseled-extra AS runtime-base


# Collects everything the chiseled runtime image can't install itself (it has no shell or apt):
# the native libraries Javbuddy needs plus their shared-library dependencies, as a ready-to-copy
# rootfs. Built on the full aspnet image, which shares the chiseled image's glibc.
FROM mcr.microsoft.com/dotnet/aspnet:11.0-resolute AS native-libs
# libfontconfig1: SkiaSharp. libwebp7, libsvtav1enc2, libdav1d7: shared libraries the ffmpeg build links
# against. libcurl3-gnutls, libmms0: shared libraries the NuGet package's libmediainfo.so links against.
# busybox-static: a ~3 MB shell and basic tools. Required, not optional: docker-entrypoint.sh runs on
# its sh and the HEALTHCHECK uses its wget; it also makes `docker exec <container> sh` work. It is
# GPL-2.0 (see THIRD-PARTY-NOTICES.md; its copyright file is shipped below).
# The upgrade is for the packages the aspnet image already has, which an install leaves at their old version.
# Every value of APT_REFRESH installs the packages anew instead of reusing the cached layer: CI passes the week,
# and a value of its own for each release. (The ffmpeg stage needs no such thing: of its apt packages, nothing
# ends up in the image.)
ARG APT_REFRESH=
# Unpinned apt packages: the base image tag floats, and exact distro versions disappear from the archive.
# hadolint ignore=DL3008
RUN apt-get update \
    && DEBIAN_FRONTEND=noninteractive apt-get upgrade -y --no-install-recommends \
    && DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends \
        libfontconfig1 libcurl3-gnutls libmms0 libwebp7 libsvtav1enc2 libdav1d7 busybox-static \
    && rm -rf /var/lib/apt/lists/*

COPY --from=ffmpeg /out/bin/ffmpeg /out/bin/ffprobe /rootfs/usr/local/bin/
COPY --from=ffmpeg /out/licenses/ /rootfs/usr/share/licenses/ffmpeg/
COPY --from=build /app/publish/libSkiaSharp.so /app/publish/libmediainfo.so /app/publish/libzen.so.0 /tmp/

# Copy each binary's resolved shared-library closure into /rootfs at the same paths, minus the
# libraries the chiseled base (/base) already ships (glibc, libstdc++, OpenSSL, zlib, zstd). cp -L stores
# the real file under the soname the loader asks for. libmediainfo.so ships in the app folder (from the NuGet
# package) and is loaded from there, but it has no RUNPATH, so its libzen.so.0 must sit in a system
# library directory (copied below); both are resolved from /tmp here and the libmediainfo.so copy is
# not repeated. /etc/fonts is fontconfig's configuration. ldd fails the build if a dependency is
# missing, so a broken closure can't ship. The second loop resolves the binaries again as in the final image, with
# the base's own loader and libraries: these can be older than the ones upgraded here, and the build fails if
# a library needs a symbol the base doesn't have yet.
# hadolint ignore=DL4006
RUN --mount=type=bind,from=runtime-base,target=/base set -eu; \
    for bin in /rootfs/usr/local/bin/ffmpeg /rootfs/usr/local/bin/ffprobe /tmp/libSkiaSharp.so /tmp/libmediainfo.so; do \
        LD_LIBRARY_PATH=/tmp ldd "$bin" | grep -q "not found" && { LD_LIBRARY_PATH=/tmp ldd "$bin"; exit 1; }; \
        LD_LIBRARY_PATH=/tmp ldd "$bin" | awk '$3 ~ /^\// {print $3}' | grep -v '^/tmp/' \
            | while read -r lib; do [ -e "/base$lib" ] && continue; cp -L --parents "$lib" /rootfs; echo "$lib" >> /tmp/copied-libs; done; \
    done; \
    libdir="/rootfs/usr/lib/$(uname -m)-linux-gnu"; mkdir -p "$libdir"; cp /tmp/libzen.so.0 "$libdir/"; \
    arch="$(uname -m)-linux-gnu"; \
    loader="$(ls /base/usr/lib/"$arch"/ld-linux-*.so.*)"; \
    for bin in /rootfs/usr/local/bin/ffmpeg /rootfs/usr/local/bin/ffprobe /tmp/libSkiaSharp.so /tmp/libmediainfo.so; do \
        resolved="$(LD_WARN=yes LD_BIND_NOW=yes "$loader" --inhibit-cache \
            --library-path "/base/usr/lib/$arch:/rootfs/usr/lib/$arch:/rootfs/lib/$arch" --list "$bin" 2>&1)" || { echo "$resolved"; exit 1; }; \
        if echo "$resolved" | grep -E 'not found|undefined symbol' || echo "$resolved" | awk '$3 ~ /^\// {print $3}' | grep -Ev '^/(base|rootfs)/'; then \
            echo "error: $bin doesn't load with the base image's libraries" >&2; exit 1; \
        fi; \
    done; \
    cp -a --parents /etc/fonts /usr/share/fontconfig /rootfs; \
    mkdir -p /rootfs/usr/bin && cp /bin/busybox /rootfs/usr/bin/busybox && for a in $(/rootfs/usr/bin/busybox --list); do [ "$a" = busybox ] || ln -sf busybox "/rootfs/usr/bin/$a"; done; \
    mkdir -p /dirs/data /dirs/cache /dirs/objects

# License notices for everything the loop above and the apt packages put into /rootfs (the chiseled
# image's own copyright files don't cover them). Each distro package that owns a copied library (or
# fontconfig's configuration) gets its Debian copyright file under /usr/share/licenses/<package>/.
# Packages are found by the files they own rather than by name, so an Ubuntu rename (libcurl3-gnutls is
# installed as libcurl3t64-gnutls) needs no change here; the lookup tries the resolved path, the path ldd
# printed (for packages still registered under /lib) and the file name. /usr/share/common-licenses
# (~300 KB) holds the GPL/LGPL texts those files refer to. busybox-static's copyright file must exist
# (the build fails otherwise); an unowned library or a package without a copyright file only warns.
# Each package is also recorded in /var/lib/dpkg/status.d: vulnerability scanners read the installed packages from
# there, and without it they don't know about these libraries (.github/workflows/image-scan.yml). The base has records
# of its own, so none of its packages may turn up here: that would be one package in two versions.
# The final `ls` lists the packages in the build log.
# hadolint ignore=DL4006
RUN --mount=type=bind,from=runtime-base,target=/base set -eu; \
    lic=/rootfs/usr/share/licenses; status=/rootfs/var/lib/dpkg/status.d; mkdir -p "$lic" "$status"; \
    cp -a --parents /usr/share/common-licenses /rootfs; \
    mkdir -p "$lic/busybox-static"; cp -L /usr/share/doc/busybox-static/copyright "$lic/busybox-static/copyright"; \
    dpkg-query -s busybox-static > "$status/busybox-static"; \
    { cat /tmp/copied-libs; echo /etc/fonts/fonts.conf; } | sort -u | while read -r f; do \
        real="$(readlink -f "$f")"; \
        dpkg-query -S "$real" 2>/dev/null || dpkg-query -S "$f" 2>/dev/null || dpkg-query -S "*/${real##*/}" 2>/dev/null \
            || echo "warning: no package owns $f" >&2; \
    done | grep -v 'diversion' | sed 's|: /.*$||' | tr ',' '\n' | sed 's/^ *//; s/:.*//' | sort -u | while read -r p; do \
            [ -d "$lic/$p" ] && continue; \
            if grep -qx "Package: $p" /base/var/lib/dpkg/status; then echo "error: $p is also in the base image" >&2; exit 1; fi; \
            dpkg-query -s "$p" > "$status/$p"; \
            if [ -f "/usr/share/doc/$p/copyright" ]; then mkdir -p "$lic/$p"; cp -L "/usr/share/doc/$p/copyright" "$lic/$p/copyright"; \
            else echo "warning: no copyright file for $p" >&2; fi; \
        done; \
    ls "$lic"

FROM runtime-base AS final

COPY --from=native-libs /rootfs/ /

# Storage tiers, owned by the unprivileged app user (a chiseled image has no apt, and busybox's sh is not worth a RUN layer just to mkdir/chown them,
# so copy empty directories in with --chown instead).
COPY --from=native-libs --chown=$APP_UID:$APP_UID /dirs/data /data
COPY --from=native-libs --chown=$APP_UID:$APP_UID /dirs/cache /cache
COPY --from=native-libs --chown=$APP_UID:$APP_UID /dirs/objects /objects
COPY --from=build --chmod=755 /src/docker-entrypoint.sh /usr/local/bin/docker-entrypoint.sh
# The program files belong to root, so the app can't rewrite itself: COPY without --chown creates /app and
# everything in it as root. Keep it before WORKDIR, which would create a missing /app owned by the base
# image's USER, the app user. Everything the app writes goes to the volumes or /tmp; AppFolderStorageGuard
# refuses to start with a storage path in here.
COPY --from=build /app/publish /app
WORKDIR /app

# Javbuddy's own license, the third-party notices and the license files of the NuGet packages
# (see THIRD-PARTY-NOTICES.md for the full list and sources).
COPY LICENSE THIRD-PARTY-NOTICES.md THIRD-PARTY-LICENSES.txt /usr/share/licenses/javbuddy/
COPY --from=build /licenses/ /usr/share/licenses/

# Image conversion allocates large native bitmaps (decoding is already scaled via SKCodec, but
# poster crops and 2560px full variants are still tens of MB); with glibc's default dynamic mmap
# threshold they fragment the heap and are never returned to the OS. Setting the trim threshold
# pins the mmap threshold at 128 KB so each bitmap is unmapped when freed. Re-measured on .NET 11 /
# SkiaSharp 4.153 (30 movies of 8000x6000 + 4000x6000 JPEGs, thumb+full for both, 8 parallel
# requests): idle RSS ~230 MB with this set vs ~470 MB without. MALLOC_ARENA_MAX=2 made it worse.
ENV MALLOC_TRIM_THRESHOLD_=131072

ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080

# Temp files (SQLite's VACUUM copy of the database, which can be as large as the database itself) go
# to /data/tmp, on the volume the maintenance task already checks for free space, not to the
# container's writable layer or a RAM-backed /tmp. Javbuddy creates the folder at startup and removes
# stale leftovers from it. Don't point TMPDIR under /cache: the cache sweep matches its files.
ENV SQLITE_TMPDIR=/data/tmp

# /healthz/live answers as soon as the web server is up and doesn't touch the database, so a slow
# SQLite lock can't flap it. start-period covers a long startup restore or migration.
HEALTHCHECK --interval=30s --timeout=5s --start-period=5m --retries=3 \
    CMD ["/usr/bin/busybox", "wget", "-q", "-O", "/dev/null", "http://127.0.0.1:8080/healthz/live"]

# Three storage tiers, each its own volume so they can sit on different storage classes:
# - /data: SQLite DB + DataProtection keys. Needs strong POSIX locking; never NFS. With Postgres
#   (Database__Provider=Postgres), backups and the r18.dev reference DB still live here (Data__Path).
# - /cache: disposable, regenerable image cache. Fast disk; safe to lose.
# - /objects: durable object store (actor photos, trickplay). Bulk capacity; NFS is fine.
ENV ConnectionStrings__Default="Data Source=/data/Javbuddy.db" \
    Data__Path=/data \
    DataProtection__KeysPath=/data/dataprotection-keys \
    ImageCache__Path=/cache \
    ObjectStore__Path=/objects
VOLUME ["/data", "/cache", "/objects"]

# $APP_UID is the base image's numeric non-root UID (1654); hadolint can't see through the variable.
# hadolint ignore=DL3066
USER $APP_UID

# A tiny busybox sh script applies UMASK, then execs dotnet (see docker-entrypoint.sh).
ENTRYPOINT ["/usr/local/bin/docker-entrypoint.sh"]
