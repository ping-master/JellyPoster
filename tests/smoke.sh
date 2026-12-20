#!/usr/bin/env bash
# Smoke test: starts a fresh Jellyfin server in Docker, puts the build from out/ into it and checks that the
# plugin loads and answers. Needs Docker and Python 3. It needs no ThePosterDB account and sends nothing to
# ThePosterDB.
#
#   ./build.sh && ./tests/smoke.sh
#
# Settings (environment variables):
#   JELLYFIN_IMAGE  image of the test server (default: jellyfin/jellyfin:12.4)
#   SMOKE_PORT      local port of the test server (default: 18096)
#   KEEP=1          keep the test server running afterwards, to look at the plugin page yourself.
#                   Remove it with: docker rm -f jellyposter-smoke
#   SMOKE_DOCKER_ARGS  extra options for "docker run", for example "--log-driver none"
set -euo pipefail
cd "$(dirname "$0")/.."
IMAGE="${JELLYFIN_IMAGE:-jellyfin/jellyfin:12.4}"
PORT="${SMOKE_PORT:-18096}"
NAME=jellyposter-smoke

if [[ ! -f out/Jellyfin.Plugin.JellyPoster.dll || ! -f out/meta.json ]]; then
    echo "Nothing to test – run ./build.sh first." >&2
    exit 2
fi

WORK=$(mktemp -d)
cleanup() {
    if [[ "${KEEP:-}" == 1 ]]; then
        echo "test server kept: http://127.0.0.1:$PORT (files in $WORK)"
        return
    fi
    docker rm -f "$NAME" >/dev/null 2>&1 || true
    rm -rf "$WORK"
}
trap cleanup EXIT

docker rm -f "$NAME" >/dev/null 2>&1 || true
VERSION=$(python3 -c 'import json; print(json.load(open("out/meta.json"))["version"])')
mkdir -p "$WORK/config/plugins/JellyPoster_$VERSION" "$WORK/cache"
cp out/Jellyfin.Plugin.JellyPoster.dll out/meta.json out/jellyfin-plugin-jellyposter.png "$WORK/config/plugins/JellyPoster_$VERSION/"
# shellcheck disable=SC2086  # SMOKE_DOCKER_ARGS is meant to be split into words
docker run -d --name "$NAME" --user "$(id -u):$(id -g)" -p "127.0.0.1:$PORT:8096" ${SMOKE_DOCKER_ARGS:-} \
    -v "$WORK/config":/config -v "$WORK/cache":/cache "$IMAGE" >/dev/null

python3 tests/smoke.py "http://127.0.0.1:$PORT" "$VERSION" "$WORK/config/log"
