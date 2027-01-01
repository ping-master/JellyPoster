# HTTP API

The plugin page talks to the server through the routes below. They exist for the plugin's own
user interface. They are not a stable public API and may change between versions.

## Access

- All routes need a Jellyfin **administrator**, except the two listed under
  [Routes without a Jellyfin login](#routes-without-a-jellyfin-login).
- Every route accepts an optional `lang` parameter, for example `?lang=de`. It sets the language
  of messages and labels in the answer. The plugin page sends the display language of the user.
  Without it the server language is used.
- Answers are JSON with camelCase names. Errors that carry a message come as `{"error": "…"}`
  with a matching HTTP status. Invalid parameters are answered with a plain 400.
- IDs of ThePosterDB titles, sets and posters are numbers. Item IDs are Jellyfin item IDs.

## Library

| Method | Path | Purpose |
|---|---|---|
| GET | `/JellyPoster/Strings?lang=` | The texts of the plugin page in one language, completed with the English ones, plus the list of available languages |
| GET | `/JellyPoster/Library` | All shows, movies and collections with the state of their posters |
| GET | `/JellyPoster/Item/{itemId}` | One title with all its posters and where they come from |
| POST | `/JellyPoster/Ignore` | Hide a title or show it again. Body: `itemId`, `ignore` |
| POST | `/JellyPoster/Undo` | Restore the original posters. Body: `itemIds` |

## ThePosterDB

| Method | Path | Purpose |
|---|---|---|
| GET | `/JellyPoster/Tpdb/Status` | The signed-in account and whether the search by ID is available |
| POST | `/JellyPoster/Tpdb/Login` | Sign the server in. Body: `login`, `password` |
| DELETE | `/JellyPoster/Tpdb/Login` | Sign the server out |
| GET | `/JellyPoster/Tpdb/Search?term=&section=` | Free search. `section` is `shows`, `movies` or `collections`. At most 30 results |
| GET | `/JellyPoster/Tpdb/Sets/{itemId}[?titleId=]` | The sets for a title by likes, each with its coverage state |
| GET | `/JellyPoster/Tpdb/Coverage/{setId}?itemId=&titleId=` | Whether one set covers everything the title needs |
| GET | `/JellyPoster/Tpdb/Set/{setId}?itemId=[&titleId=]` | One set for one title: the current poster and the matching set poster for each item |
| GET | `/JellyPoster/Tpdb/Singles?itemId=[&titleId=&season=&page=]` | Single posters for one item by likes |
| GET | `/JellyPoster/Tpdb/Reihe/{itemId}` | For a collection: the creators who have sets for several of its parts |
| GET | `/JellyPoster/Tpdb/ReiheCoverage/{itemId}?uploader=` | What one creator covers for a whole collection, with the plan for applying it |
| GET | `/JellyPoster/Tpdb/SetLibrary/{setId}[?itemId=]` | All titles in the library that a set has posters for |
| GET | `/JellyPoster/Tpdb/RememberedSets` | The remembered sets |
| POST | `/JellyPoster/Tpdb/RememberSet` | Remember or forget a set. Body: `setId`, `remember` |
| POST | `/JellyPoster/Tpdb/Apply` | Apply chosen posters of a set to one title. Body: `setId`, `itemId`, `titleId`, `posterIds`, `remember` |
| POST | `/JellyPoster/Tpdb/ApplySingle` | Apply one poster to one item. Body: `titleId`, `season`, `page`, `posterId`, `targetId`, `language` |
| GET | `/JellyPoster/Tpdb/Jobs` | The running jobs and those that finished in the last 30 minutes |
| POST | `/JellyPoster/Tpdb/Jobs` | Start a job over several titles. Body: `kind` (`set` or `reihe`), `title`, `context`, `rememberSetId`, `steps` |
| POST | `/JellyPoster/Tpdb/Like` | Like a poster or take the like back. Body: `posterId`, `setId` or `titleId`, `season`, `page`, `language` |
| POST | `/JellyPoster/Tpdb/Choose` | Save the ThePosterDB title for an item, or clear the choice. Body: `itemId`, `titleId` |
| POST | `/JellyPoster/Tpdb/SeasonMap` | Save or delete the season mapping of a show. Body: `itemId`, `titleId`, `map` |

Applying does not depend on the browser. Once a request to `Apply`, `ApplySingle` or `Jobs` has
reached the server, the posters are applied even if the page is closed.

## Routes without a Jellyfin login

Two routes can be reached without signing in to Jellyfin. Both only hand out images.

**`GET /JellyPoster/Tpdb/Img?u=`** returns a preview image. The plugin page shows previews in
`<img>` tags, and the browser does not send the Jellyfin login with those. The route only accepts
preview addresses on `https://images.theposterdb.com/`, ThePosterDB's public image server, in the
form ThePosterDB uses for them (no other host, port, query or fragment). It answers from the
plugin's cache. It only fetches a missing preview from ThePosterDB if the plugin has handed out
that address itself, on a page it read from ThePosterDB or in a cached set. Other addresses are
answered with 404, so the route cannot be used to fill the cache or to make the server download
images for someone else.

**`GET /JellyPoster/Bild/Original?…&sig=&v=`** is the image address of the source "ThePosterDB"
in Jellyfin's "Edit images" dialog. The dialog loads this address in the browser to show the
image, and the browser sends no login with it. The link is therefore signed:

- The plugin creates the link and signs it with HMAC-SHA256, using a random key that is created
  once per server (`bildlink-schluessel.bin`).
- A link is valid for one hour and for exactly one poster of one title. The preview address `v`
  is part of the signature.
- A link with a wrong signature, or an expired one, is answered with 403.
- The address is relative to the server (including its base path), so it works with whatever
  address the browser uses to reach Jellyfin.
- When the browser loads it as an image (`Sec-Fetch-Dest: image`, or an `Accept` header that
  starts with `image/`), the route returns only the preview from `v`, from the plugin's cache.
  Otherwise, for example when you open the image in a new tab, it returns the full poster. The
  full poster is kept in memory for ten minutes, so opening the same link again does not download
  it again, and opening it does not count as choosing it.

When you select an image in the dialog, Jellyfin's own download request
(`POST /Items/{itemId}/RemoteImages/Download`) is handled by the plugin inside the server: it
checks the signature, downloads the full poster through the server's ThePosterDB sign-in and
saves it as Jellyfin would. Jellyfin itself never has to reach the address over the network,
which often fails behind Docker or a reverse proxy. Other image sources are not affected.

Without the signature anyone who can reach the server could download posters through the
server's ThePosterDB sign-in.

Jellyfin asks image sources for every signed-in user, but only administrators may save an image.
The source "ThePosterDB" therefore answers only requests of administrators (and API keys). Other
users get an empty list, so they can neither make the server search ThePosterDB nor receive
signed links. Automatic metadata refreshes, which run without a request, are not affected.

## Direct link to a title

The plugin page opens a title directly if its address contains the item ID:

```
…/web/#/configurationpage?name=JellyPoster&item=<ItemId>
```
