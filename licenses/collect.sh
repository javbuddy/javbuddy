#!/usr/bin/env bash
# Puts the license files of every NuGet package in a publish output into <target>/<package id>/, for the image's
# /usr/share/licenses (run by the Dockerfile):
#
#   licenses/collect.sh <publish folder> <NuGet packages folder> <target folder>
#
# A package's own license and notice files are taken from the package. Many ship none, so this folder holds the texts
# of those, copied from the package's source repository. A folder here covers the package it is named after and all
# whose id continues it: `sqlitepclraw` covers `sqlitepclraw.core`. The closest name counts. A package that has a
# license file in neither place fails the build: copy the text into a folder here.
# Folders here that belong to no package (bootstrap) are for files that are checked in under wwwroot.
set -euo pipefail
shopt -s nullglob nocaseglob

publish=$1 packages=$2 target=$3
texts=$(dirname "$(realpath "$0")")

mapfile -t published < <(sed -n 's/^ *"path": "\([^"]*\)".*/\1/p' "$publish/Javbuddy.deps.json")
if [ ${#published[@]} -eq 0 ]; then
    echo "No packages found in $publish/Javbuddy.deps.json" >&2
    exit 1
fi
# blazor.web.js: published as a web file, so Javbuddy.deps.json doesn't list its package.
for folder in "$packages"/microsoft.aspnetcore.app.internal.assets/*/; do
    published+=("microsoft.aspnetcore.app.internal.assets/$(basename "$folder")")
done

missing=()
for package in "${published[@]}"; do
    id=${package%/*}
    mkdir -p "$target/$id"

    files=("$packages/$package"/{license,licence,copying,notice,third*party*notices}*)
    [ ${#files[@]} -eq 0 ] || cp -R "${files[@]}" "$target/$id/"

    name=$id
    while [ ! -d "$texts/$name" ] && [[ $name == *.* ]]; do name=${name%.*}; done
    [ ! -d "$texts/$name" ] || cp -R "$texts/$name"/* "$target/$id/"

    found=("$target/$id"/{license,licence,copying}*)
    [ ${#found[@]} -gt 0 ] || missing+=("$package")
done

if [ ${#missing[@]} -gt 0 ]; then
    echo "No license text for: ${missing[*]}. Add it under licenses/ (see licenses/collect.sh)." >&2
    exit 1
fi

mkdir -p "$target/bootstrap"
cp -R "$texts"/bootstrap/* "$target/bootstrap/"
chmod -R u=rwX,go=rX "$target"
