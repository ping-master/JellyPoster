# How it works

This page is for readers who want to know what JellyPoster does behind the buttons: how it talks
to ThePosterDB, how the automation decides, and what it stores. For everyday use, the
[README](../README.md) is enough.

JellyPoster is unofficial and not affiliated with Jellyfin or ThePosterDB. It reads the regular
web pages of theposterdb.com (search results, title pages, set pages) and uses the same download
links that a signed-in visitor clicks.

## Sign-in

- **One sign-in per server.** It is shared by all Jellyfin administrators and by the scheduled
  task. Signing in again replaces the previous sign-in.
- **The password is not stored.** It is sent once to ThePosterDB's sign-in form. After that only
  the session cookies are kept, in `tpdb-sitzung.json`. On systems other than Windows the file is
  created readable and writable by the Jellyfin user only (mode 600). On Windows it gets the
  permissions of the plugin's data folder, so make sure only the account that runs Jellyfin can
  read that folder.
- **The session survives restarts.** The cookies are loaded again when the server starts.
- **Expired sessions are noticed.** If ThePosterDB answers like it does for a visitor who is not
  signed in, the plugin marks the session as expired and asks you to sign in again.
- **Signing out** discards the cookies and deletes the file. The session stays valid at
  ThePosterDB until it expires there or you change your ThePosterDB password.
- **The account name is not logged.** Messages about signing in, failed sign-ins and expired
  sessions in the Jellyfin log do not contain the account name or what was typed into the form.

Searching and looking at sets works without a sign-in. Downloading and liking need it. A like is
sent to ThePosterDB under the signed-in account, in the same way as the heart button on the
website.

## Finding a title on ThePosterDB

1. **By ID, if possible.** When signed in, the plugin first tries ThePosterDB's advanced search
   with the IDs Jellyfin knows: TVDB and TMDb for shows, TMDb for collections, TMDb and IMDb for
   movies. This search needs TPDb Pro. Without it ThePosterDB redirects the request; the plugin
   notices that once per sign-in and stops trying.
2. **By name.** It searches with the original title (if it is written in Latin script), then
   with the name in Jellyfin, then with the title from a folder named `Title (Year)`. For a
   collection it also tries the common beginning of its movies' titles. It prefers an entry
   whose name matches and whose year differs by at most one.
3. **Empty duplicates are skipped.** If the entry it picked has no posters, up to three other
   fitting entries are tried.
4. **Your choice wins.** A title chosen with "Change" is saved in `titel-wahl.json` and is also
   used by the automation.

## Sets and matching

For a title, the plugin loads the first two pages of its ThePosterDB page, sorted by likes. With
a preferred language it loads one more page, filtered by that language, if ThePosterDB offers the
language for this title.

To find out whether a set covers everything you have, the plugin needs the set's layout, that
is, the list of posters in it. Sets with fewer posters than you need count as incomplete right
away. The others are checked one after another. Specials do not count.

Complete sets are listed in this order: the set your current posters come from, sets in your
preferred language, other sets by the creator of your current posters, then the rest by likes.
Sets by the creators you enter under "Preferred creators" in the settings are marked "preferred".
The list is empty until you fill it in.

Posters on ThePosterDB are named after their title, for example `Title (Year)`,
`Title (Year) - Season 2` or `… Collection`. The plugin matches these names against your library
by name and year, in this order:

1. The name and the original title of each movie, show and collection in Jellyfin. For a
   collection also without its suffix ("Collection", "Filmreihe" and similar).
2. The English title from the folder name of a movie or show, as Radarr and Sonarr create it
   (`Title (Year)`), and for a collection the common start of the titles of its movies. Here a
   collection only counts if exactly one collection fits.
3. For collections only, a looser comparison that ignores "The Complete" before "Collection" and
   a leading "The" ("The Matrix Collection" finds "Matrix"). It is used only if it finds exactly
   one collection. Additions in brackets still count: "X (Spin-off)" is a different series
   than "X".

There is no built-in alias list. If a title is still not found, add your own alias under
"Additional aliases" in the settings, one per line: `Name on ThePosterDB = Name in Jellyfin`.
An alias takes effect in steps 1 and 2: the plugin then looks for the Jellyfin name you entered.

### Season numbering

The plugin compares the seasons in your library with the season list on the ThePosterDB title
page. The numbering counts as different if

- your library has a season that ThePosterDB does not list, or
- the show has ended and ThePosterDB lists more seasons than your library.

In that case season posters are only assigned through a mapping that you save once
(`staffel-zuordnung.json`). The show's main poster is not affected.

The mapping can be opened and changed on every show with seasons, also when both sides use the same
numbers. Seasons that you add after saving a one-to-one mapping (1 = 1, 2 = 2 …) are matched by their
number automatically. Seasons that you set to "no poster" stay without one.

## Pacing and rate limits

- **At most one request per second** to theposterdb.com, pages and downloads alike, counted
  across everything the plugin does.
- **HTTP 429.** If ThePosterDB answers "too many requests", the pause it asks for (`Retry-After`
  or `X-RateLimit-Reset`) applies to all following requests. Without such a header the pause is
  30 seconds. Pauses are limited to between 2 seconds and 1 hour.
- **Short pauses are waited out.** Up to two minutes the plugin waits and repeats a page request
  or download, at most twice. Sign-in and likes are never repeated.
- **Long pauses are reported.** If the pause is longer than two minutes, requests fail right away
  until the pause is over, with a message such as "ThePosterDB is limiting requests – please try
  again in 5 minutes."
- **Used-up quota.** If a response says that the request quota is used up
  (`X-RateLimit-Remaining`), the plugin pauses before the next request on its own.
- **Jobs stop instead of hammering.** If ThePosterDB still limits requests after the pauses, a
  running job ends, and you apply the remaining titles later.

Preview images are loaded from ThePosterDB's public image server, `images.theposterdb.com`, with
at most four requests at a time.

## Downloads

- **Single posters** are downloaded through the download link on the poster's page.
- **Set ZIPs.** When at least two posters of a set are needed, and they are at least half of the
  set or at least eight posters, the plugin downloads the set's ZIP once instead of every poster
  separately. A job over several titles counts the posters of all its titles for this.
- **Limits.** A ZIP may be up to 2 GB and may take up to 30 minutes.
- **Fallback.** If the ZIP cannot be loaded, or a poster cannot be found in it without doubt, the
  poster is downloaded separately. A ZIP that failed is not tried again for at least 15 minutes.
- **Storing.** JPEG files are saved unchanged. Other formats are converted to JPEG.

ZIPs are kept in Jellyfin's cache directory, in `jellyposter-zips/`. They are removed after 15
minutes without use and whenever the server starts or stops.

## Caches

| What | Where | How long |
|---|---|---|
| Web pages of ThePosterDB | Memory | 30 minutes |
| Set layouts | `tpdb-sets/` | 7 days |
| Preview images | `tpdb-cache/` | Removed after 60 days without use; the folder is kept below 1 GB, oldest first |

The scheduled task "Clean up caches" runs weekly (Sunday, 04:00). Besides the preview images it
removes set layouts older than 7 days, leftover temporary files and image signatures of poster
versions that have been replaced since. Anything removed is loaded again when it is needed.

## User agent and headers

The plugin sends an ordinary browser user agent, by default that of Chrome on Windows, in the
newest stable version at the time the plugin was built. You can change it under "Advanced" →
"User agent for ThePosterDB" in the settings. It also sends the usual `Accept`,
`Accept-Language` and `Referer` headers. It does not imitate client hints or TLS fingerprints.

## Applying, replacing, restoring

- **Backup.** Before a poster is replaced for the first time, the current one is saved in
  `backup/`. This happens once per item, so the backup always holds the poster from before
  JellyPoster.
- **Record.** For every applied poster, `applied.json` records the set, the creator and the
  time, plus the path and modification time of the image file that Jellyfin saved.
- **Replaced posters.** If that path or time no longer matches, the poster was replaced in
  Jellyfin afterwards, by hand or by a metadata refresh. The plugin shows it as "replaced" and
  the automation leaves it alone.
- **Restore.** "Restore original" saves the backup as the poster again and removes the record.
  If the item had no poster before, there is nothing to restore; you can delete the current
  poster in Jellyfin under "Edit images".

To see whether a poster of a set is already in use, the plugin compares small greyscale
signatures of the images. They are kept in `signaturen.json`.

## Automation

The scheduled task "Apply sets to new additions" is listed in Jellyfin's scheduled tasks under
"JellyPoster". Its default trigger is daily at 05:30. In addition, the plugin starts it 20 minutes
after the last season, show, movie or collection was added, so that the library scan can finish
first.

**Same creator for gaps.** The task looks at shows and collections that already have posters from
a set. Movies that are not in a collection are not part of this.

- The creator is the one most posters of the show or collection come from.
- For each missing poster, the task opens the matching ThePosterDB page (for a season, the title
  page filtered by that season) and looks for a poster by this creator on the first three pages.
  It does not matter whether the poster is part of a set or was uploaded on its own.
- Seasons of a show with different numbering are skipped until a mapping is saved.
- Hidden titles and replaced posters are skipped.
- A show or collection with new items is looked up at most once every 7 days, one with only older
  gaps at most once every 30 days. The times are kept in `tpdb-nachsehen.json`.

**Remembered sets.** For each remembered set the task looks for titles in your library that

- were added after the set was remembered,
- have no set poster yet and no replaced poster,
- are covered completely by the set, and
- are not hidden.

These titles get their posters from the set. The set's layout comes from the 7-day cache, so
posters that the creator adds later are found as well.

**Switches.** Both are on by default.

- Without "Automatically apply sets to new additions" the task does nothing at all. This includes
  the remembered sets.
- Without "Also fill older gaps" the task only handles items that were added after the show or
  collection got its set posters.

Without a ThePosterDB sign-in the task does nothing either.

## Image provider

JellyPoster registers "ThePosterDB" as an image source in Jellyfin, for the posters of movies,
shows, seasons and collections.

- In Jellyfin's "Edit images" dialog it lists the posters of the title by likes (the first two
  pages). It needs the plugin's sign-in and answers administrators only. For a season of a show
  with different numbering it lists nothing until a mapping is saved.
- The dialog shows previews that the plugin serves from its cache; nothing is downloaded through
  the sign-in while you browse. The full image is only downloaded when you select one, or when you
  open an image in a new tab: the plugin handles selecting inside the server and records creator
  and set, as it does for posters applied on its own page.
- During automatic metadata refreshes the provider downloads nothing by default. The setting
  "Also use ThePosterDB when refreshing metadata" turns that on. Jellyfin's own image fetcher
  settings of each library then decide where it is used.

## Jobs

Applying a set to several titles, or one creator to a whole collection, runs as a job on the
server. Jobs run one after another. They keep running when you leave the page, and finished jobs
are kept for 30 minutes. Jobs live in memory: a server restart cancels a running job, and
the posters applied up to that point stay.

## Stored data

Everything is stored in the plugin's data folder, `Jellyfin.Plugin.JellyPoster/`, inside
Jellyfin's plugin directory.

| File or folder | Content |
|---|---|
| `applied.json` | Which poster of which set was applied to which item, with the details needed to detect replaced posters |
| `backup/` | The original poster of every item, saved once before the first replacement |
| `gemerkte-sets.json` | Remembered sets |
| `staffel-zuordnung.json` | Season mappings |
| `titel-wahl.json` | Manually chosen ThePosterDB titles |
| `ignoriert.json` | Hidden titles |
| `tpdb-sitzung.json` | Account name and session cookies of the ThePosterDB sign-in (mode 600) |
| `bildlink-schluessel.bin` | Random key that signs image links (mode 600), see [api.md](api.md) |
| `signaturen.json` | Image signatures used to recognise posters that are already applied |
| `tpdb-nachsehen.json` | When the automation last looked up a show or collection |
| `*.bak` | The previous version of `applied.json`, `gemerkte-sets.json`, `staffel-zuordnung.json`, `titel-wahl.json`, `ignoriert.json` and `tpdb-nachsehen.json` |
| `tpdb-cache/` | Preview images |
| `tpdb-sets/` | Cached set layouts |

These files are written completely before they replace the old version, and the old version is
kept as `<file>.bak`. If a file cannot be read, for example after a power failure, the plugin does not
overwrite it: it renames it to `<file>.broken-<time>`, writes a warning to the log and reads the
`.bak` file instead.

Images are only processed up to 50 MB per file and 60 megapixels (at most 16,000 pixels per side).
Larger images are refused with an error for that poster.

The settings from the "Settings" tab are saved as the plugin's configuration by Jellyfin itself.
