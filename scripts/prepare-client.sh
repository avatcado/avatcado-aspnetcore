#!/bin/sh
set -eu

work=${1:?Supply the temporary release directory}
candidate="$work/reviewed/Avatcado.0.1.0.nupkg"
revision=${AVATCADO_DOTNET_REVISION:-}

fail() {
    echo "$1" >&2
    exit 1
}

if [ -n "${AVATCADO_DOTNET_NUPKG:-}" ]; then
    [ -z "$revision" ] || fail "Select one reviewed SDK source."
    cp "$AVATCADO_DOTNET_NUPKG" "$candidate"
    if command -v sha256sum >/dev/null; then
        digest=$(sha256sum "$candidate" | cut -d' ' -f1)
    else
        digest=$(shasum -a 256 "$candidate" | cut -d' ' -f1)
    fi
    [ -n "$digest" ] && [ "$digest" = "${AVATCADO_DOTNET_SHA256:-}" ] ||
        fail "The SDK digest differs from the reviewed package."
else
    [ -z "${AVATCADO_DOTNET_SHA256:-}" ] || fail "Supply the reviewed local SDK package."
    case "$revision" in
        *[!0-9a-f]*|'') fail "Set AVATCADO_DOTNET_REVISION to a reviewed SDK commit." ;;
    esac
    [ "${#revision}" = 40 ] || fail "The reviewed commit must use all 40 hexadecimal digits."
    source_dir="$work/client"
    git init --quiet "$source_dir"
    export GIT_TERMINAL_PROMPT=0
    git -C "$source_dir" -c credential.helper= -c core.hooksPath=/dev/null fetch --quiet --depth=1 --no-tags \
        https://github.com/avatcado/avatcado-dotnet.git "$revision"
    [ "$(git -C "$source_dir" rev-parse --verify 'FETCH_HEAD^{commit}')" = "$revision" ] ||
        fail "SDK commit mismatch."
    git -C "$source_dir" -c core.hooksPath=/dev/null checkout --quiet --detach "$revision"
    dotnet restore "$source_dir/src/Avatcado" --source "$AVATCADO_TEST_FEED" --disable-parallel --no-http-cache
    dotnet pack "$source_dir/src/Avatcado" -c Release --no-restore --output "$work/reviewed" --disable-build-servers -m:1
fi

[ -s "$candidate" ] || fail "The required Avatcado SDK package is missing."
