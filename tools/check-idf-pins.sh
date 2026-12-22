#!/usr/bin/env sh
# Fails if the places that pin ESP-IDF do not agree (#21). firmware/Dockerfile is the reference,
# because Dependabot moves it; every error line says what to change next. Checked against it:
# the image (tag and digest) in every workflow that uses one, the idf pin in idf_component.yml, the
# version in dependencies.lock and the versions named in the README.
# It proves that the places agree, not that the digest belongs to the tag: Docker pulls by digest
# and ignores the tag.
# Usage: tools/check-idf-pins.sh [repo root]
set -eu

cd "${1:-$(dirname "$0")/..}"
failed=0

fail() {
    echo "::error file=$1::$1: $2"
    failed=1
}

image="$(sed -n 's/^FROM[[:space:]]\{1,\}//p' firmware/Dockerfile)"
if ! printf '%s\n' "$image" | grep -Eqx 'espressif/idf:v[0-9]+\.[0-9]+(\.[0-9]+)?@sha256:[0-9a-f]{64}' \
    || [ "$(printf '%s\n' "$image" | wc -l)" -ne 1 ]; then
    fail firmware/Dockerfile "needs exactly one line FROM espressif/idf:vX.Y.Z@sha256:<digest>, found '$image'"
    exit 1
fi
tag="${image#*:}"
tag="${tag%@*}"
version="${tag#v}"
# The first release of a line has the image tag v6.2, but the version 6.2.0. From such a tag
# Dependabot offers no three-part one (remove_more_precise_tags in its docker update checker)
case "$version" in
    *.*.*) ;;
    *)
        echo "::warning file=firmware/Dockerfile::Dependabot does not offer patch releases such as $tag.1 from the tag $tag; look for them by hand"
        version="$version.0"
        ;;
esac

# Every line outside a comment that names the image; whatever is not exactly the reference fails
for file in .github/workflows/*.yml .github/workflows/*.yaml; do
    [ -e "$file" ] || continue
    found="$(grep -v '^[[:space:]]*#' "$file" | grep 'espressif/idf' \
        | sed -e 's/^[[:space:]]*\(image\|container\):[[:space:]]*//' -e 's/[[:space:]]\{1,\}#.*$//' || true)"
    case "$file" in
        */ci.yml | */release.yml)
            if [ -z "$found" ]; then
                fail "$file" "no espressif/idf image found; the firmware job must use $image"
            fi
            ;;
    esac
    for other in $(printf '%s\n' "$found" | sort -u); do
        if [ "$other" != "$image" ]; then
            fail "$file" "image is $other; set it to $image as in firmware/Dockerfile"
        fi
    done
done

manifest=firmware/main/idf_component.yml
pin="$(sed -n 's/^  idf:[[:space:]]*"\{0,1\}\([^"#]*\).*/\1/p' "$manifest")"
if [ "$pin" != "==$version" ]; then
    fail "$manifest" "idf pin is '$pin'; set it to \"==$version\", the version of the image in firmware/Dockerfile"
fi

lock=firmware/dependencies.lock
locked="$(awk '/^  [^ ]/ { idf = ($0 == "  idf:") } idf && $1 == "version:" { print $2 }' "$lock")"
if [ "$locked" != "$version" ]; then
    fail "$lock" "idf version is '$locked'; run idf.py update-dependencies with ESP-IDF $tag and commit the new file"
fi

# "ESP-IDF v6.1.1" and "ESP-IDF `==6.1.1`"; other wordings are not seen
named="$(grep -Eo 'ESP-IDF (v|`==)[0-9]+(\.[0-9]+)+' README.md | sed 's/^[^0-9]*//' | sort -u)"
if [ -z "$named" ]; then
    fail README.md "names no ESP-IDF version; the build section must say ESP-IDF v$version"
fi
for other in $named; do
    if [ "$other" != "$version" ]; then
        fail README.md "names ESP-IDF $other; change it to $version"
    fi
done

if [ "$failed" -ne 0 ]; then
    exit 1
fi
echo "all ESP-IDF pins agree: $image"
