# JellyPoster

![JellyPoster](assets/jellyfin-plugin-jellyposter.png)

JellyPoster is a plugin for Jellyfin that gives your library one consistent look. It finds poster
**sets** on [ThePosterDB](https://theposterdb.com) for your shows, seasons, movies and collections,
shows your current poster next to the new one, and applies a whole set with one click. Seasons and
movies that arrive later get a matching poster automatically.

JellyPoster is an unofficial plugin. It is not affiliated with or endorsed by Jellyfin or
ThePosterDB. You need your own ThePosterDB account to download posters. Please respect
ThePosterDB's terms and the creators who share their work there.

## What it does

- **Shows where your library stands.** One overview tells you which titles are complete, which
  have gaps (such as a new season without a set poster) and which still use default posters.
- **Finds sets that fit.** For each title you see the sets from ThePosterDB, sorted by likes. Sets
  that cover everything you have come first.
- **Lets you look first.** Every poster is shown as "Current" next to "New". Apply a whole set, a
  few posters or just one. Your old poster is saved, and "Restore original" brings it back.
- **Looks after new arrivals.** A new season, or a new movie in a collection, gets a poster by the
  same creator as the rest.
- **Respects your choices.** A poster you replace in Jellyfin yourself is left alone, and titles
  you hide are never changed automatically.

The interface is in English and German, following the display language set in Jellyfin. It
follows the Jellyfin theme and works with mouse, keyboard and on phones.

## What you need

- Jellyfin server 12.4. The releases of JellyPoster are built for this version.
- A ThePosterDB account.
- Only if you build the plugin from source: Docker, Python 3 and curl.

## Install

JellyPoster comes from its own plugin repository. You add it to Jellyfin once.

1. In Jellyfin, open **Dashboard → Plugins → Manage Repositories** and choose "New Repository".
2. Enter any name under "Repository Name", for example `JellyPoster`, and this address under
   "Repository URL":

   ```
   https://raw.githubusercontent.com/ping-master/JellyPoster/main/manifest.json
   ```

3. JellyPoster now appears in the plugin catalog under "Metadata". Install it.
4. Jellyfin tells you that the server needs to be restarted. Restart it. After that, "JellyPoster"
   is in the dashboard menu.

Jellyfin updates the plugin automatically when a new release is published. You can uninstall it
on Jellyfin's plugin page.

For a server version other than 12.4, build the plugin from the source code with `build.sh`.
[docs/building.md](docs/building.md) describes the steps.

## First steps

1. Open **Dashboard → JellyPoster**.
2. Press "Sign in" in the bar at the top of the page and sign in to ThePosterDB. This applies to
   the whole server. Without it you can browse, but not download or like.
3. On the "Posters" tab, pick a title. JellyPoster looks it up on ThePosterDB and lists its sets.
   Open one. Each poster is shown as "Current" next to "New".
4. Press "Apply all (…)". The number on the button is the number of posters that will be applied.
   Or tick some posters and press "Apply selected", or use "Apply only this one" below a poster.

Things you will probably do next:

- **Pick single posters.** "Individual posters" in the title view lists the posters for one item
  by likes, including posters that are not part of a set.
- **Use one set for many titles.** An opened set lists under "Also in this set" the other titles
  in your library it has posters for. Those marked "suggested" are included in "Apply all (…)".
  You can also paste a set's link or number into "Set link or number" on the "Settings" tab.
  Several titles are applied as a job that keeps running on the server.
- **Let sets be remembered.** If a set also has posters for other titles, "Apply all (…)" and
  "Apply selected" make JellyPoster remember it. Titles from that set that you add later get their
  posters automatically. The "Settings" tab lists the "Remembered sets"; "Forget" removes one.
- **Give a whole franchise one style.** For a collection that contains shows, "Whole collection
  from one creator" lets you pick one creator for all parts and shows what would change.
- **Hide a title.** "Hide" tells the automation to leave a title alone. The "Hidden" filter lists
  these titles, and "Show" brings one back.
- **Go back.** "Restore original" puts back the poster an item had before JellyPoster replaced it.

## Automatic posters for new seasons and movies

JellyPoster adds the scheduled task "Apply sets to new additions" to Jellyfin. By default it runs
once a day at 05:30, and 20 minutes after new seasons, shows, movies or collections were added.

- If a show or collection has posters from a set and one is missing, for example for a new season
  or a new movie in the collection, the task looks for a poster by the **same creator** and
  applies it.
- A title from a remembered set that you added after remembering the set gets its posters from
  that set, if the set covers the whole title and the title has no set posters yet.
- Hidden titles and posters you replaced in Jellyfin yourself are never touched.
- The task needs the ThePosterDB sign-in. It asks ThePosterDB about a show or collection at most
  once a week for new items and once a month for older gaps.

To turn it off, untick "Automatically apply sets to new additions" on the "Settings" tab. If you
only untick "Also fill older gaps", new items still get posters, but older gaps stay as they are.

## Good to know

**ThePosterDB counts the seasons differently.** ThePosterDB follows TMDb. If your library follows
TVDB, some shows differ: 3 seasons in your library may be 5 parts on ThePosterDB, and anime
seasons are often split into arcs. Applying by number would put the wrong poster on a season. For
such a show JellyPoster asks you once to "Map" your seasons, and leaves its season posters out
until then.

**You changed a poster in Jellyfin afterwards.** JellyPoster notices this and marks the poster as
"replaced". The automation does not overwrite it, and it is not preselected when you open a set.

**A title is not found, or the wrong one is picked.** JellyPoster searches ThePosterDB by name and
year. Use "Change" in the title view to choose another entry or to search yourself, ideally by the
English title. Your choice is remembered. With a TPDb Pro account, the plugin also searches by
TVDB, TMDb or IMDb ID.

**"ThePosterDB is limiting requests".** ThePosterDB only accepts a certain number of requests in
a short time. JellyPoster sends at most one request per second to the website and waits when
asked to. If the wait would be longer than two minutes, it stops and tells you when to try again.
Posters applied up to then stay.

**Preferred language.** With "Preferred language on ThePosterDB" on the "Settings" tab, sets and
posters in that language are listed first and marked. "Textless" is one of the choices.

**What is stored.** Your ThePosterDB password is used once to sign in and is not stored. The
server keeps only the session cookies. JellyPoster also stores which poster it applied where, the
original posters, remembered sets, season mappings, chosen and hidden titles, and cached preview
images. Everything stays on your server ([list of files](docs/how-it-works.md#stored-data)).

## Limitations

- ThePosterDB is the only source. Other sources such as MediUX are not supported.
- JellyPoster cannot read the text on a poster, such as "Season 1" or the name of an arc. The
  automation always uses the same creator as the rest of the show, so the style stays consistent.
- Collections whose name on ThePosterDB is entirely different from the name in Jellyfin are not
  found automatically. Choose the title once by hand.
- Jobs for several titles live in the server's memory. A server restart cancels a running job.
  Posters applied up to that point stay.

## More

- [Building from source and how releases are made](docs/building.md)
- [Testing a build with one command](docs/building.md#testing)
- [How it works: ThePosterDB, automation, stored data](docs/how-it-works.md)
- [HTTP API](docs/api.md)
- [Translating JellyPoster](TRANSLATING.md)
- License: GPL-3.0, see [LICENSE](LICENSE)
