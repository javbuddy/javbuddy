#!/usr/bin/env bash
# Which image tags a release may take. A release that is run again must not replace its :X.Y.Z, and an older one, or a
# patch for an older minor, must not move the other tags back: whoever pulls them would get an older Javbuddy, which
# refuses the newer database.
#
#   release-tags.sh vX.Y.Z <image> < tags
#
# On standard input, one per line: the tags of all published releases that are not pre-releases, this one included.
# Prints published= (whether :X.Y.Z exists already), and minor=, major= and latest= for :X.Y, :X and :latest (true or
# false). A release that isn't in the list, or whose version isn't plain X.Y.Z, is a pre-release and takes none of
# them. A higher version only counts when its image exists. Any other registry error fails the script.
set -euo pipefail

version=${1#v} image=$2
plain='^[0-9]+\.[0-9]+\.[0-9]+$'

has_image() {
    local error
    if error=$(docker buildx imagetools inspect "$image:$1" 2>&1 > /dev/null < /dev/null); then return 0; fi
    if [[ $error == *': not found' ]]; then return 1; fi
    echo "$error" >&2
    exit 1
}

published=false
if has_image "$version"; then
    published=true
    echo "::warning::$image:$version is already published and stays as it is; this run's build is not used." >&2
fi

minor=false major=false latest=false
released=$(sed 's/^v//' | grep -E "$plain" | sort -uV || true)
if [[ $version =~ $plain ]] && grep -qxF "$version" <<< "$released"; then
    minor=true major=true latest=true
    holder=
    while read -r higher; do
        if has_image "$higher"; then
            latest=false holder=$higher
            if [[ $higher == "${version%%.*}."* ]]; then major=false; fi
            if [[ $higher == "${version%.*}."* ]]; then minor=false; fi
        else
            echo "::warning::Release $higher has no image, so it doesn't count as a higher version. Run its workflow again." >&2
        fi
    done < <(awk -v version="$version" 'higher; $0 == version { higher = 1 }' <<< "$released")
    if [ -n "$holder" ]; then
        echo "::warning::$image:latest stays where it is: $holder is a higher version than $version." >&2
    fi
fi

printf '%s\n' "published=$published" "minor=$minor" "major=$major" "latest=$latest"
