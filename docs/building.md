# Building from source and releases

The normal way to install JellyPoster is its plugin repository, as described in the
[README](../README.md#install). This page is for two other cases:

- You want to **build the plugin yourself**, for example for a server version other than 12.4 or
  to try a change. The script `build.sh` builds the plugin and can copy it into Jellyfin's plugin
  directory.
- You want to know, or you maintain, **how releases and the plugin repository are made**. See
  [Releases and the plugin repository](#releases-and-the-plugin-repository).

A build can be checked with one command, see [Testing](#testing).

## What you need

- A Jellyfin server. The plugin is written for version 12.4 and is compiled against the DLLs of
  your own server.
- Docker. The build runs inside the `mcr.microsoft.com/dotnet/sdk:10.0` image, so you do not need
  a .NET SDK on the host. Docker is needed for the build even if Jellyfin itself runs without it.
- Bash and Python 3.
- curl, to read the server version (unless you set `TARGET_ABI`) and the current Chrome version
  (unless you set `CHROME_MAJOR`, see below).

## What the script does

`./build.sh` runs these steps in order and stops at the first error.

1. **Reference DLLs.** It copies seven DLLs of the server into `Jellyfin.Plugin.JellyPoster/lib/`:
   `MediaBrowser.Common`, `MediaBrowser.Controller`, `MediaBrowser.Model`, `Jellyfin.Data`,
   `Jellyfin.Database.Implementations`, `Jellyfin.Extensions` and `SkiaSharp`. They come from the
   folder `/jellyfin/` inside the Jellyfin container (`docker cp`) or from `JELLYFIN_DLL_DIR`.
2. **Server version.** It reads the version of the running server from
   `<JELLYFIN_URL>/System/Info/Public`, which needs no login, and uses it as `targetAbi`. A
   version with three parts gets `.0` appended. If `TARGET_ABI` is set, the server is not asked.
   If the server cannot be reached and `TARGET_ABI` is not set, the script stops with exit code 4.
3. **Chrome version.** The plugin's default user agent is that of Chrome on Windows (see
   [How it works](how-it-works.md#user-agent-and-headers)). An outdated Chrome version sent from a
   server address is a common bot signal, so every build asks Google's version history
   (`versionhistory.googleapis.com`) for the newest major version of Chrome on the stable channel
   for Windows and builds it into the DLL. If `CHROME_MAJOR` is set, nothing is looked up. If the
   lookup fails, for example without network access, the script prints a warning and goes on with
   the fallback `FallbackChromeMajor` in `TpdbClient.cs`. It stops with exit code 5 if
   `CHROME_MAJOR` is not a version number with two or three digits.
4. **Analyzer packages.** On the first run it restores the code analyzers into
   `Jellyfin.Plugin.JellyPoster/.nuget/`. This step needs network access once. After that the
   build runs offline.
5. **Translation check.** It runs `python3 tests/i18n_check.py` (see below).
6. **Compile.** It deletes `out/` and builds the plugin in Release mode into `out/`, in a
   container without network access. Only errors, warnings and the result line are printed.
7. **Metadata.** It writes `out/meta.json` and copies the plugin image into `out/`.

The output names the Chrome version and where it came from, and its last line is
`built: … (targetAbi <version>, Chrome <major version>)`.

The Chrome version is stored in the DLL as the assembly metadata `ChromeMajor`, not in
`meta.json`. Two builds of the same source give the same DLL only with the same Chrome version:
to rebuild a release exactly, set `CHROME_MAJOR` to the version named in its build log. A user
agent entered in the plugin settings ("User agent for ThePosterDB") still takes precedence over
the built-in one.

With `--install`, the script does not build. It copies `Jellyfin.Plugin.JellyPoster.dll`,
`meta.json` and the image from `out/` into `<PLUGIN_DIR>/JellyPoster_<version>/`. The version is
read from `out/meta.json`.

## Settings

`build.sh` reads these environment variables:

| Variable | Meaning | Default |
|---|---|---|
| `JELLYFIN_CONTAINER` | Name of the Jellyfin Docker container. The reference DLLs are copied from it, and `--install` checks whether it is running. | `jellyfin` |
| `JELLYFIN_DLL_DIR` | A directory that holds the server DLLs, for example `/usr/lib/jellyfin/bin`. If set, nothing is copied from a container. | not set |
| `JELLYFIN_URL` | Base URL of the running server. Only used to read the server version for `targetAbi`. | `http://127.0.0.1:8096` |
| `TARGET_ABI` | Sets `targetAbi` directly, for example `12.4.0.0`. | not set |
| `CHROME_MAJOR` | Chrome major version of the default user agent, for example `143`. If set, the current version is not looked up. Without it and without network, `FallbackChromeMajor` in `TpdbClient.cs` is used. | not set |
| `PLUGIN_DIR` | Jellyfin's plugin directory on the host. Required for `--install`. | not set |
| `OWNER` | Value of `owner` in `meta.json`. | `ping-master` |

## Installing your build

Three things are worth knowing about `--install`:

- **Jellyfin must be stopped.** The script exits with code 3 while the container named in
  `JELLYFIN_CONTAINER` is running. A DLL must never be copied into a running instance.
- **Build first.** `--install` only copies what an earlier `./build.sh` left in `out/`. Without a
  finished build it exits with code 2. Build while the server is running, because the build asks
  it for its version.
- **Older versions are renamed, not deleted.** If `PLUGIN_DIR` already contains a folder
  `JellyPoster_<other version>`, it is renamed to the new version's name, so that there is no
  second copy next to it.

### Jellyfin in Docker

```bash
./build.sh                        # server running
docker stop jellyfin
PLUGIN_DIR=/path/to/jellyfin/config/plugins ./build.sh --install
docker start jellyfin
```

If your container has another name, or the server listens somewhere else, set the variables on
every call:

```bash
JELLYFIN_CONTAINER=my-jellyfin JELLYFIN_URL=http://localhost:9000 ./build.sh
```

### Jellyfin without Docker

Point `JELLYFIN_DLL_DIR` at the folder with the server DLLs:

```bash
JELLYFIN_DLL_DIR=/usr/lib/jellyfin/bin ./build.sh      # server running
# stop Jellyfin
PLUGIN_DIR=/path/to/plugins ./build.sh --install
# start Jellyfin
```

Two things differ from the Docker case:

- The script can only check a Docker container. It cannot see whether a server that runs without
  Docker is stopped. Make sure of that yourself before you run `--install`.
- `imagePath` in `meta.json` is written for the folder layout inside the official container
  (`/config/plugins/JellyPoster_<version>/…`).

### Updating a build from source

A plugin installed with `build.sh` is updated the same way it was installed.

- **After a Jellyfin update:** build and install again. The script fetches the DLLs of the new
  server and sets the new `targetAbi`.
- **New plugin version:** update your copy of the repository, then build and install again.

## What ends up in `meta.json`

`meta.json` tells Jellyfin about the plugin. The script writes the name, the fixed plugin ID
(`guid`), `version`, `targetAbi`, `owner`, a description, the changelog line of the version, the
build time, the category `Metadata`, `autoUpdate: false`, the image path and the name of the DLL.

The version number is set at the top of `build.sh` (`VERSION`) and passed to the compiler.

This file is only used for a build from source. When the plugin is installed from the plugin
repository, Jellyfin writes `meta.json` itself.

## Releases and the plugin repository

A Jellyfin plugin repository is a JSON file that lists plugins and their versions. For JellyPoster
it is `manifest.json` in the root of the Git repository. Users add this address to Jellyfin:

```
https://raw.githubusercontent.com/ping-master/JellyPoster/main/manifest.json
```

Each version in the manifest points to a ZIP file that is attached to a GitHub release. The ZIP
is named `jellyposter_<version>.zip` and contains only `Jellyfin.Plugin.JellyPoster.dll`. Jellyfin
writes `meta.json` itself and downloads the plugin image from the address in the manifest.

Releases are built for Jellyfin 12.4 (`targetAbi` `12.4.0.0`). Jellyfin updates a plugin that was
installed from the repository automatically when a new release is published.

### Publishing a release

1. Set `VERSION` and `CHANGELOG` at the top of `build.sh` and commit the change to `main`.
2. Push a tag named `v<version>`, for example `v1.4.2.2`. The tag must point at the newest commit
   of `main`.

The rest is done by the workflow `.github/workflows/release.yml`, which runs for every pushed tag
that starts with `v`. It has two jobs. The first one builds and tests with read access only and
without credentials in its checkout, because the build runs code from outside the repository (the
.NET SDK image and the analyzer packages):

1. It checks out `main` and stops if the tag does not point at its newest commit.
2. It pulls the image `jellyfin/jellyfin:12.4` and creates a container named `jellyfin` from it,
   without starting it. `build.sh` copies the reference DLLs from this container.
3. It runs `./build.sh` with `TARGET_ABI=12.4.0.0`, that is, the translation check and the strict
   build. The build looks up the current Chrome version, so every release carries the Chrome
   version of its release day. The log names it. If the lookup fails, the run shows a warning
   and the release is built with the fallback.
4. It runs the smoke test, `./tests/smoke.sh`, and stops if a check fails. See [Testing](#testing).
5. It stops if the version in `out/meta.json` does not match the tag.
6. It hands on the DLL and `meta.json` to the second job.

The second job is the only one that may write to the repository. It starts from a fresh checkout
of `main`, so nothing from the build can change the scripts it runs:

1. It stops if the tag no longer points at the newest commit of `main`.
2. It runs `tools/release.py`, which writes the ZIP and updates `manifest.json`.
3. It creates the GitHub release "JellyPoster <version>" with the ZIP. The release notes are the
   changelog line.
4. It commits `manifest.json` to `main` and pushes it.

The actions used by the workflows are pinned to full commit SHAs. The tag each SHA stands for is
noted next to it.

The Jellyfin version that releases are built for is set in one place, at the top of the workflow
(`JELLYFIN_IMAGE` and `TARGET_ABI`).

### `tools/release.py`

The script packages a finished build. Run `./build.sh` first. It

- reads version, name, description and the other details from `out/meta.json`,
- writes `out/jellyposter_<version>.zip` with the DLL as its only file,
- calculates the MD5 checksum of the ZIP, which is what Jellyfin's manifest format uses,
- adds the version to `manifest.json` as the first entry, or replaces the entry if the version is
  already listed. If the file does not exist yet, it is created.

The ZIP is reproducible. The file inside it gets a fixed date and fixed permissions, so the same
DLL always gives the same checksum.

| Option | Meaning | Default |
|---|---|---|
| `--base-url` | Address of the folder the ZIP will be downloaded from. The file name is appended to it. | required |
| `--image-url` | Address of the plugin image shown in the catalog. | required |
| `--out` | Folder with the build output. The ZIP is written there too. | `out` |
| `--manifest` | The manifest to update. Point it at another file to try the script without touching the real manifest. | `manifest.json` |

The workflow calls it like this:

```bash
python3 tools/release.py \
    --base-url  https://github.com/ping-master/JellyPoster/releases/download/v<version> \
    --image-url https://raw.githubusercontent.com/ping-master/JellyPoster/main/assets/jellyfin-plugin-jellyposter.png
```

### What is in `manifest.json`

The manifest is a list with one entry per plugin. The entry for JellyPoster has these fields:

| Field | Content |
|---|---|
| `guid` | The fixed ID of the plugin |
| `name`, `description`, `overview`, `owner`, `category` | Taken from `out/meta.json` of the build that was packaged last |
| `imageUrl` | Address of the plugin image (`--image-url`) |
| `versions` | The released versions, newest first |

Each entry in `versions` has these fields:

| Field | Content |
|---|---|
| `version` | The plugin version |
| `changelog` | The changelog line of the version |
| `targetAbi` | The Jellyfin version the release was built for |
| `sourceUrl` | Download address of the ZIP (`--base-url` plus the file name) |
| `checksum` | MD5 checksum of the ZIP |
| `timestamp` | Build time (UTC) |

## Checks during the build

Every warning fails the build. `Jellyfin.Plugin.JellyPoster.csproj` sets `TreatWarningsAsErrors`,
`AnalysisMode=All`, `AnalysisLevel=latest-all` and `EnforceCodeStyleInBuild`. Nullable reference
types are on, and XML documentation is mandatory.

The analyzers are the ones the Jellyfin server uses: StyleCop, SerilogAnalyzer,
MultithreadingAnalyzer, IDisposableAnalyzers and BannedApiAnalyzers. Their rules are configured
in `.editorconfig`, `stylecop.json` and `BannedSymbols.txt`.

Apart from the analyzers, the plugin uses no NuGet packages. It only references the DLLs of the
server, which is why the compile step works without network access.

### Translation check

`tests/i18n_check.py` compares the files in `Localization/` with the code. It fails if

- a text key used in the code is missing in `en.json`,
- `en.json` contains a key that is not used anywhere,
- a language file contains a key that `en.json` does not have,
- the placeholders of a text differ from the English text,
- a language translates only some of the plural forms of a text,
- a file is not a flat JSON object of texts.

Empty texts count as "not translated yet" and are not an error. See
[TRANSLATING.md](../TRANSLATING.md) for the translator's view.

## Testing

The repository has a smoke test that you can start with one command after a build:

```bash
./build.sh && ./tests/smoke.sh
```

It needs Docker and Python 3. It needs no ThePosterDB account and sends nothing to ThePosterDB.

The test starts a fresh Jellyfin 12.4 server in a Docker container, puts the build from `out/`
into it and runs Jellyfin's first-run wizard. The test server can only be reached from the same
machine. Then the test makes 26 checks and prints one line per check, starting with `ok` or
`FAIL`. If a check fails, it exits with code 1. Afterwards it removes the test server and its
files. A run takes about 20 seconds. The first run also has to download the Jellyfin image.

### What is checked

- The plugin is loaded and active, has the expected version, and its image is found.
- The plugin page is served.
- The interface texts are delivered in English and in German.
- The library overview answers for an empty library.
- The ThePosterDB status says that nobody is signed in.
- Both scheduled tasks are registered.
- A user without administrator rights is created. The plugin's routes refuse this user.
- Access checks without a Jellyfin login: the library route asks for a login, the route for
  preview images refuses addresses outside ThePosterDB's image server and addresses with a query,
  serves an image from its cache, and does not fetch an address that the plugin did not hand out.
  The signed image link refuses a wrong signature.
- The server log contains no errors from the plugin.

### What is not checked

The smoke test does not apply posters, and it covers nothing that talks to ThePosterDB: sign-in,
search, sets, downloads, likes and the work of the automation. There is no automated test for
these parts in the repository. The plugin page is only checked for being served. It is not
operated in a browser.

### Settings of the test

| Variable | Meaning | Default |
|---|---|---|
| `JELLYFIN_IMAGE` | Image of the test server | `jellyfin/jellyfin:12.4` |
| `SMOKE_PORT` | Local port of the test server | `18096` |
| `KEEP` | With `KEEP=1` the test server keeps running afterwards, so that you can open the plugin page yourself. The output shows its address and the password of the user `admin`. Remove it with `docker rm -f jellyposter-smoke`. | not set |
| `SMOKE_DOCKER_ARGS` | Extra options for `docker run`, for example `--log-driver none` | not set |

Without a finished build in `out/`, the script exits with code 2.

### In the workflows

- `.github/workflows/test.yml` builds the plugin and runs the smoke test on every push to `main`
  and on pull requests.
- `.github/workflows/release.yml` runs it right after the build. If a check fails, no release is
  created.

## For contributors

What you can run today:

- `./build.sh` runs the translation check and the strict build.
- `./tests/smoke.sh` runs the smoke test on the finished build, see [Testing](#testing).
- `python3 tests/i18n_check.py` runs the translation check on its own. It needs only Python 3.

These are all automated checks of the repository. There are no automated UI tests, and no
automated tests for applying posters or for anything that talks to ThePosterDB.

Where things are:

| Path | Content |
|---|---|
| `Jellyfin.Plugin.JellyPoster/` | The C# source of the plugin |
| `Jellyfin.Plugin.JellyPoster/Api/` | The HTTP controllers and their request types, see [api.md](api.md) |
| `Jellyfin.Plugin.JellyPoster/Web/jellyposter.html` | The whole user interface in one file, embedded in the DLL |
| `Jellyfin.Plugin.JellyPoster/Localization/` | The UI texts, one JSON file per language, embedded in the DLL |
| `tests/i18n_check.py` | The translation check |
| `tests/smoke.sh` | The smoke test: starts the test server and calls `tests/smoke.py` |
| `tests/smoke.py` | The checks of the smoke test |
| `build.sh` | Build and install script |
| `tools/release.py` | Packages a build as a release ZIP and updates `manifest.json` |
| `.github/workflows/test.yml` | Builds and runs the smoke test on every push to `main` and on pull requests |
| `.github/workflows/release.yml` | The release workflow, started by a version tag |
| `manifest.json` | The plugin repository that Jellyfin reads. It is written by the release workflow |

Code comments and the XML documentation are in German. Log messages are in English, so that they
can be shared in issues.
