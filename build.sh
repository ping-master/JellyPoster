#!/usr/bin/env bash
# Build JellyPoster (Jellyfin plugin) and install it.
#   ./build.sh            build into out/ – run this while Jellyfin is running (it reads the server version),
#                         or set TARGET_ABI
#   ./build.sh --install  copy the finished build from out/ into $PLUGIN_DIR/JellyPoster_<version>/ –
#                         only while Jellyfin is stopped (never copy a DLL into a running instance);
#                         an older folder JellyPoster_* is renamed, not deleted. Does not build.
# Usual order: ./build.sh → stop Jellyfin → ./build.sh --install → start Jellyfin.
#
# Settings (environment variables):
#   JELLYFIN_CONTAINER  name of the Jellyfin Docker container (default: jellyfin). The reference DLLs are copied from it.
#   JELLYFIN_DLL_DIR    alternatively a directory that holds the server DLLs (e.g. /usr/lib/jellyfin/bin); skips docker cp.
#   JELLYFIN_URL        base URL of the running server, used to read its version for targetAbi (default: http://127.0.0.1:8096).
#   TARGET_ABI          set targetAbi yourself instead of asking the server (e.g. 12.4.0.0).
#   CHROME_MAJOR        Chrome major version of the default user agent (e.g. 143) instead of looking up the current stable one.
#                       Without network the lookup fails and the build goes on with FallbackChromeMajor from TpdbClient.cs.
#   PLUGIN_DIR          Jellyfin's plugin directory on the host; required for --install.
#   OWNER               value of "owner" in meta.json (default: ping-master).
#
# Code analysis is strict (see .editorconfig and Jellyfin.Plugin.JellyPoster.csproj): every warning is an error and stops the build.
# The build runs offline in the .NET SDK image against the DLLs of your server, so the plugin always matches the
# server version. Run it again after a Jellyfin update.
set -euo pipefail
cd "$(dirname "$0")"
VERSION=1.4.5.0
CHANGELOG="1.4.5.0: Security and robustness fixes: preview images are only fetched for addresses the plugin handed out itself, the ThePosterDB image source answers administrators only, a weekly task keeps the caches small, saved data keeps a backup copy, and the ThePosterDB account name no longer appears in the log."
JELLYFIN_CONTAINER="${JELLYFIN_CONTAINER:-jellyfin}"
JELLYFIN_URL="${JELLYFIN_URL:-http://127.0.0.1:8096}"
OWNER="${OWNER:-ping-master}"
SDK_IMAGE=mcr.microsoft.com/dotnet/sdk:10.0
PROJECT=Jellyfin.Plugin.JellyPoster
DLLS="MediaBrowser.Common MediaBrowser.Controller MediaBrowser.Model Jellyfin.Data Jellyfin.Database.Implementations Jellyfin.Extensions SkiaSharp"

if [[ "${1:-}" == "--install" ]]; then
    : "${PLUGIN_DIR:?set PLUGIN_DIR to the plugin directory of your Jellyfin server}"
    if [[ ! -f out/Jellyfin.Plugin.JellyPoster.dll || ! -f out/meta.json ]]; then
        echo "Nothing to install – run ./build.sh first (while Jellyfin is running)." >&2
        exit 2
    fi
    if [[ "$(docker inspect -f '{{.State.Running}}' "$JELLYFIN_CONTAINER" 2>/dev/null)" == "true" ]]; then
        echo "Jellyfin is running – stop it first, run ./build.sh --install, then start it again." >&2
        exit 3
    fi
    VERSION=$(python3 -c 'import json; print(json.load(open("out/meta.json"))["version"])')
    DEST="$PLUGIN_DIR/JellyPoster_$VERSION"
    for OLD in "$PLUGIN_DIR"/JellyPoster_*; do
        if [[ -d "$OLD" && "$OLD" != "$DEST" && ! -d "$DEST" ]]; then
            mv "$OLD" "$DEST"   # version change: rename the folder instead of placing a second copy next to it
            echo "renamed: $OLD → $DEST"
        fi
    done
    mkdir -p "$DEST"
    cp out/Jellyfin.Plugin.JellyPoster.dll out/meta.json out/jellyfin-plugin-jellyposter.png "$DEST/"
    echo "installed to $DEST – now start Jellyfin"
    exit 0
fi

mkdir -p "$PROJECT/lib"
for f in $DLLS; do
    if [[ -n "${JELLYFIN_DLL_DIR:-}" ]]; then
        cp "$JELLYFIN_DLL_DIR/$f.dll" "$PROJECT/lib/"
    else
        docker cp "$JELLYFIN_CONTAINER:/jellyfin/$f.dll" "$PROJECT/lib/" >/dev/null
    fi
done

ABI="${TARGET_ABI:-}"
if [[ -z "$ABI" ]]; then
    # /System/Info/Public needs no login
    if ! INFO=$(curl -sf "$JELLYFIN_URL/System/Info/Public"); then
        echo "Cannot reach Jellyfin at $JELLYFIN_URL – build while the server is running, or set TARGET_ABI (e.g. 12.4.0.0)." >&2
        exit 4
    fi
    ABI=$(python3 -c 'import json,sys; print(json.loads(sys.argv[1])["Version"])' "$INFO")
fi
case "$ABI" in *.*.*.*) ;; *) ABI="$ABI.0" ;; esac

# Chrome version of the default user agent (TpdbClient.DefaultUserAgent): an outdated Chrome from a server address counts as a
# bot signal, so every build takes the current stable major version of Chrome for Windows from Google's version history.
# CHROME_MAJOR sets it yourself, also to rebuild a release exactly (the build log names the version). If the lookup fails, the
# build goes on with FallbackChromeMajor from TpdbClient.cs.
CHROME_FALLBACK=$(sed -n 's/.*const string FallbackChromeMajor = "\([1-9][0-9]\{1,2\}\)";.*/\1/p' "$PROJECT/TpdbClient.cs")
if [[ -z "$CHROME_FALLBACK" ]]; then
    echo "Cannot read a valid FallbackChromeMajor from $PROJECT/TpdbClient.cs." >&2
    exit 5
fi
CHROME="${CHROME_MAJOR:-}"
if [[ -n "$CHROME" ]]; then
    if [[ ! "$CHROME" =~ ^[1-9][0-9]{1,2}$ ]]; then
        echo "CHROME_MAJOR must be a Chrome major version such as $CHROME_FALLBACK, not \"$CHROME\"." >&2
        exit 5
    fi
    CHROME_FROM="set by CHROME_MAJOR"
else
    CHROME=$(curl -sSf --connect-timeout 5 --max-time 15 \
        "https://versionhistory.googleapis.com/v1/chrome/platforms/win/channels/stable/versions?orderBy=version%20desc&pageSize=1" \
        | python3 -c 'import json,sys; print(json.load(sys.stdin)["versions"][0]["version"].split(".")[0])' 2>/dev/null) || CHROME=""
    if [[ "$CHROME" =~ ^[1-9][0-9]{1,2}$ ]]; then
        CHROME_FROM="current stable version for Windows"
    else
        WARNING="Cannot look up the current Chrome version – using the fallback $CHROME_FALLBACK from TpdbClient.cs. Set CHROME_MAJOR to choose one."
        if [[ -n "${GITHUB_ACTIONS:-}" ]]; then echo "::warning::$WARNING"; else echo "warning: $WARNING" >&2; fi
        CHROME=$CHROME_FALLBACK
        CHROME_FROM="fallback, lookup failed"
    fi
fi
echo "Chrome version of the default user agent: $CHROME ($CHROME_FROM)"

# The analyzer packages (StyleCop & Co.) live in $PROJECT/.nuget/ – fetched once with network access (NuGet also checks for
# known vulnerabilities then); after that everything builds offline, which is why the audit is off for the build.
if [[ ! -d "$PROJECT/.nuget/packages/stylecop.analyzers" ]]; then
    docker run --rm -u "$(id -u):$(id -g)" -e HOME=/tmp -e DOTNET_CLI_TELEMETRY_OPTOUT=1 -e DOTNET_NOLOGO=1 \
        -v "$PWD":/src -w "/src/$PROJECT" "$SDK_IMAGE" dotnet restore
fi

# Translations must match the code (missing or orphaned keys, placeholders, plural forms) – otherwise stop
python3 tests/i18n_check.py

rm -rf out
docker run --rm --network none -u "$(id -u):$(id -g)" -e HOME=/tmp -e DOTNET_CLI_TELEMETRY_OPTOUT=1 -e DOTNET_NOLOGO=1 \
    -v "$PWD":/src -w "/src/$PROJECT" "$SDK_IMAGE" \
    dotnet build -c Release -o /src/out -p:Version="$VERSION" -p:ChromeMajor="$CHROME" -p:NuGetAudit=false 2>&1 \
    | grep -E ' error | warning |Warning\(s\)|Error\(s\)|Build succeeded' | sed 's#/src/##' | sort -u
test -f out/Jellyfin.Plugin.JellyPoster.dll

python3 - "$VERSION" "$ABI" "$OWNER" "$CHANGELOG" > out/meta.json <<'EOF'
import datetime, json, sys
version, abi, owner, changelog = sys.argv[1:5]
print(json.dumps({
    "category": "Metadata",
    "changelog": changelog,
    "description": "Consistent poster sets from ThePosterDB for shows, seasons, movies and collections – with preview, completeness check and automatic season posters.",
    "guid": "0fb34f9e-eb29-406f-8324-92274329468a",
    "name": "JellyPoster",
    "overview": "Apply ThePosterDB sets with a preview",
    "owner": owner,
    "targetAbi": abi,
    "timestamp": datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
    "version": version,
    "status": "Active",
    "autoUpdate": False,
    "imagePath": f"/config/plugins/JellyPoster_{version}/jellyfin-plugin-jellyposter.png",
    "assemblies": ["Jellyfin.Plugin.JellyPoster.dll"],
}, indent=2, ensure_ascii=False))
EOF
# Catalog image (Jellyfin reads imagePath at startup; the path above is the one inside the official container)
cp assets/jellyfin-plugin-jellyposter.png out/
echo "built: out/Jellyfin.Plugin.JellyPoster.dll (targetAbi $ABI, Chrome $CHROME)"
