#!/usr/bin/env bash
# Tests release-tags.sh with a made-up registry. Run by CI on every push, because the real thing only runs when a
# release is published.
set -euo pipefail

script=$(dirname "$0")/release-tags.sh
failed=0

# Stands in for "docker buildx imagetools inspect <image>:<version>"; IMAGES are the versions that have an image.
# shellcheck disable=SC2329 # called by release-tags.sh
docker() {
    local version=${4##*:}
    if [ "$IMAGES" = down ]; then echo "ERROR: connection refused" >&2; return 1; fi
    if [[ " $IMAGES " == *" $version "* ]]; then return 0; fi
    echo "ERROR: registry.example/app:$version: not found" >&2
    return 1
}
export -f docker

# check <what> <tag> <expected published minor major latest> <versions with an image> <released tags...>
check() {
    local what=$1 tag=$2 expected=$3 actual
    export IMAGES=$4
    shift 4
    actual=$(printf '%s\n' "$@" | bash "$script" "$tag" registry.example/app 2> /dev/null | sed 's/.*=//' | paste -sd ' ') || actual=error
    if [ "$actual" != "$expected" ]; then
        echo "FAILED: $what ($tag): expected '$expected', got '$actual'" >&2
        failed=1
    fi
}

# warns <what> <tag> <expected text of a warning> <versions with an image> <released tags...>
warns() {
    local what=$1 tag=$2 expected=$3 warnings
    export IMAGES=$4
    shift 4
    warnings=$(printf '%s\n' "$@" | bash "$script" "$tag" registry.example/app 2>&1 > /dev/null)
    if ! grep -qF "::warning::$expected" <<< "$warnings"; then
        echo "FAILED: $what ($tag): expected the warning '$expected', got '$warnings'" >&2
        failed=1
    fi
}

check "the newest release"                 v0.22.0      "false true true true"    "0.21.1 0.21.0"        v0.22.0 v0.21.1 v0.21.0
check "the very first release"             v0.1.0       "false true true true"    ""                     v0.1.0
check "an old release run again"           v0.20.1      "true true false false"   "0.21.0 0.20.1 0.20.0" v0.21.0 v0.20.1 v0.20.0
check "an old patch run again"             v0.20.0      "true false false false"  "0.21.0 0.20.1 0.20.0" v0.21.0 v0.20.1 v0.20.0
check "a half-finished release run again"  v0.21.0      "true true true true"     "0.21.0 0.20.1"        v0.21.0 v0.20.1
check "a patch for an older minor"         v0.20.2      "false true false false"  "0.21.0 0.20.1"        v0.20.2 v0.21.0 v0.20.1
check "a patch for an older major"         v1.4.3       "false true true false"   "2.0.0 1.4.2"          v1.4.3 v2.0.0 v1.4.2 v1.3.9
check "an older minor of an older major"   v1.3.10      "false true false false"  "2.0.0 1.4.2"          v1.3.10 v2.0.0 v1.4.2 v1.3.9
check "1.0.0 after 0.x"                    v1.0.0       "false true true true"    "0.99.0"               v1.0.0 v0.99.0 v0.9.10
check "numbers, not text"                  v0.10.0      "false true true true"    "0.9.2 0.2.0"          v0.9.2 v0.10.0 v0.2.0
check "a major that starts like another"   v1.0.1       "false true true false"   "10.0.0 1.0.0"         v1.0.1 v10.0.0 v1.0.0
check "a minor that starts like another"   v0.2.4       "false true false false"  "0.21.0 0.20.1"        v0.2.4 v0.21.0 v0.20.1
check "a pre-release"                      v1.0.0-rc.1  "false false false false" "0.21.0"               v0.21.0
check "a pre-release listed as a release"  v1.0.0-rc.1  "false false false false" "0.21.0"               v1.0.0-rc.1 v0.21.0
check "marked as pre-release on GitHub"    v0.22.0      "false false false false" "0.21.0"               v0.21.0
check "a pre-release doesn't hold it back" v0.21.1      "false true true true"    "1.0.0-rc.1 0.21.0"    v0.21.1 v1.0.0-rc.1 v0.21.0
check "nothing released"                   v0.1.0       "false false false false" ""                     ""
check "a higher version without an image"  v0.21.1      "false true true true"    "0.21.0"               v0.22.0 v0.21.1 v0.21.0
check "one with and one without an image"  v0.21.1      "false true false false"  "0.22.0"               v0.23.0 v0.22.0 v0.21.1
check "the registry can't be asked"        v0.22.0      "error"                   down                   v0.22.0 v0.21.0

warns "names what keeps :latest"           v0.20.2      "registry.example/app:latest stays where it is: 0.22.0 is" "0.22.0 0.21.0" v0.22.0 v0.21.0 v0.20.2
warns "names a release without an image"   v0.21.1      "Release 0.22.0 has no image"                              "0.21.0"        v0.22.0 v0.21.1 v0.21.0

[ "$failed" = 0 ] && echo "release-tags.sh: all cases pass"
exit "$failed"
