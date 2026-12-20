using System.Globalization;
using System.Text.RegularExpressions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Model.Entities;
using MP = MediaBrowser.Model.Entities.MetadataProvider;

namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Findet den ThePosterDB-Titel zu einem Jellyfin-Element (angemeldet per TVDB/TMDb/IMDb-ID, sonst Name + Jahr).
/// </summary>
internal static class TpdbFinder
{
    private static readonly Regex LatinTitle = new(@"^[\p{IsBasicLatin}\p{IsLatin-1Supplement}\p{IsLatinExtended-A}\s\p{P}]+$", RegexOptions.Compiled);

    // Ordner nach Radarr/Sonarr-Schema „Titel (Jahr)“ – der Titel ist der englische von TMDb/TVDB („Money Heist (2017)“), dahinter evtl. „{tmdb-…}“.
    private static readonly Regex FolderPattern = new(@"^(.+?)\s*\((\d{4})\)", RegexOptions.Compiled);

    // Folgenummern und Füllwörter am Ende eines Titelstamms („Harry Potter and the“ → „Harry Potter“, „Bad Boys II“ → „Bad Boys“).
    private static readonly Regex StemTail = new(@"^(\d+|ii|iii|iv|vi|vii|viii|ix|part|chapter|vol|teil|and|the|of|a|an|in|und|der|die|das)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // Wörter, die allein keinen Bezug herstellen: „Die Hard“ hat mit „Die Schöne und das Biest“ nichts zu tun.
    private static readonly HashSet<string> Filler = new(StringComparer.Ordinal)
    {
        "the", "a", "an", "of", "and", "in", "on", "to", "for", "with", "at", "by", "from", "part", "movie", "film", "collection", "trilogy", "saga", "series",
        "die", "der", "das", "den", "dem", "des", "ein", "eine", "einer", "und", "im", "am", "auf", "mit", "von", "vom", "zu", "zum", "zur", "teil", "filmreihe", "sammlung", "reihe",
        "le", "la", "les", "de", "du", "et", "un", "une", "el", "los", "las", "il", "lo", "gli",
    };

    /// <summary>
    /// Bestimmt den Suchbereich für ein Element.
    /// </summary>
    /// <param name="item">Das Element.</param>
    /// <returns>„shows“, „collections“ oder „movies“.</returns>
    public static string Section(BaseItem item) => item switch
    {
        Series => "shows",
        BoxSet => "collections",
        _ => "movies",
    };

    /// <summary>
    /// Findet den Titel. Die Treffer enthalten immer auch die Namenssuche, damit alle Einträge zur Auswahl stehen.
    /// </summary>
    /// <param name="s">Die ThePosterDB-Sitzung.</param>
    /// <param name="item">Das Element.</param>
    /// <param name="ct">Das Abbruch-Token.</param>
    /// <param name="choice">Der von Hand gewählte Titel (gibt es eine Serie mehrfach, z. B. „Money Heist“ und „Money Heist (Netflix)“).</param>
    /// <returns>Treffer, gewählter Titel und wie er gefunden wurde.</returns>
    public static async Task<(List<TpdbTitle> Hits, TpdbTitle? Chosen, string Via)> FindAsync(TpdbSession s, BaseItem item, CancellationToken ct, string? choice = null)
    {
        var section = Section(item);
        var category = section switch { "shows" => "Shows", "collections" => "Collections", _ => "Movies" };
        var hits = new List<TpdbTitle>();
        var via = "Name";
        if (s.LoggedInAs is not null)
        {
            var ids = item switch
            {
                Series => new[] { ("tvdb_id", item.GetProviderId(MP.Tvdb)), ("tmdb_id", item.GetProviderId(MP.Tmdb)) },
                BoxSet => new[] { ("tmdb_id", item.GetProviderId(MP.Tmdb)) },
                _ => new[] { ("tmdb_id", item.GetProviderId(MP.Tmdb)), ("imdb_id", item.GetProviderId(MP.Imdb)) },
            };
            foreach (var (field, id) in ids)
            {
                if (string.IsNullOrEmpty(id))
                {
                    continue;
                }

                hits = await s.SearchByIdAsync(category, field, id, ct).ConfigureAwait(false);
                if (hits.Count > 0)
                {
                    via = field switch { "tvdb_id" => "TVDB-ID", "imdb_id" => "IMDb-ID", _ => "TMDb-ID" };
                    break;
                }
            }
        }

        var terms = Terms(item);
        var byId = hits.ToList();
        foreach (var t in terms)
        {
            hits.AddRange((await s.SearchAsync(t, section, ct).ConfigureAwait(false)).Where(h => hits.All(x => x.Id != h.Id)));
            if (hits.Any(h => Fits(h, terms, item.ProductionYear)))
            {
                break;
            }
        }

        if (choice is not null && TpdbClient.IsId(choice))
        {
            var c = hits.FirstOrDefault(h => h.Id == choice) ?? new TpdbTitle(choice, Localizer.T("title.chosen"), "N/A");
            if (hits.All(h => h.Id != choice))
            {
                hits.Insert(0, c);
            }

            return (Related(hits, byId, c, terms, item), c, "gespeichert");
        }

        var chosen = byId.FirstOrDefault()
                     ?? Alternatives(hits, item).FirstOrDefault()
                     ?? hits.Where(h => YearFits(h, item.ProductionYear)).OrderBy(h => YearDiff(h, item.ProductionYear)).FirstOrDefault();
        return (Related(hits, byId, chosen, terms, item), chosen, byId.Count > 0 ? via : "Name");
    }

    /// <summary>
    /// Wie FindAsync, liefert aber auch die erste Titelseite (nach Likes). Ist ein automatisch gewählter Eintrag leer
    /// (ThePosterDB hat manche Titel doppelt, z. B. „The Simpsons (1990)“ ohne Poster neben dem echten von 1989),
    /// wird der nächste passende Eintrag genommen.
    /// </summary>
    /// <param name="s">Die ThePosterDB-Sitzung.</param>
    /// <param name="item">Das Element.</param>
    /// <param name="ct">Das Abbruch-Token.</param>
    /// <param name="choice">Der von Hand gewählte Titel.</param>
    /// <returns>Treffer, gewählter Titel, wie er gefunden wurde, und seine erste Titelseite.</returns>
    public static async Task<(List<TpdbTitle> Hits, TpdbTitle? Chosen, string Via, TpdbTitlePage? Page)> ResolveAsync(TpdbSession s, BaseItem item, CancellationToken ct, string? choice = null)
    {
        var (hits, chosen, via) = await FindAsync(s, item, ct, choice).ConfigureAwait(false);
        if (chosen is null)
        {
            return (hits, null, via, null);
        }

        var page = await s.TitlePageAsync(chosen.Id, 1, null, ct, "Likes").ConfigureAwait(false);
        if (page.Cards.Count > 0 || via == "gespeichert")
        {
            return (hits, chosen, via, page);
        }

        foreach (var alt in Alternatives(hits, item).Where(h => h.Id != chosen.Id).Take(3))
        {
            var p = await s.TitlePageAsync(alt.Id, 1, null, ct, "Likes").ConfigureAwait(false);
            if (p.Cards.Count > 0)
            {
                return (hits, alt, via + ", skipped empty duplicate entry", p);
            }
        }

        return (hits, chosen, via, page);
    }

    /// <summary>
    /// Bestimmt die Treffer mit passendem Namen und Jahr (±1), genaues Jahr zuerst.
    /// </summary>
    /// <param name="hits">Die Treffer.</param>
    /// <param name="item">Das Element.</param>
    /// <returns>Die passenden Treffer.</returns>
    public static List<TpdbTitle> Alternatives(List<TpdbTitle> hits, BaseItem item)
    {
        // Bei Sammlungen zuerst Einträge mit Sammlungszusatz: „The NeverEnding Story Collection“ vor dem gleichnamigen Einzeleintrag.
        var terms = Terms(item);
        return hits.Where(h => Fits(h, terms, item.ProductionYear))
            .OrderBy(h => item is BoxSet && !SetMapper.CollectionSuffix.IsMatch(h.Name) ? 1 : 0)
            .ThenBy(h => YearDiff(h, item.ProductionYear))
            .ToList();
    }

    /// <summary>
    /// Bestimmt die englischen Stämme einer Sammlung: erst aus den Ordnernamen ihrer Filme, dann aus deren Originaltiteln.
    /// </summary>
    /// <param name="box">Die Sammlung.</param>
    /// <returns>Die Stämme (0 bis 2), z. B. „The Lord of the Rings“ für „Der Herr der Ringe Filmreihe“.</returns>
    internal static IEnumerable<string> CollectionStems(BoxSet box)
    {
        // nur Filme: selbst angelegte Serien-Reihen (mehrere Serien eines Franchise) sind keine Filmsammlungen auf ThePosterDB
        var movies = box.GetLinkedChildren()
            .Where(m => m is Movie && !m.IsVirtualItem)
            .OrderBy(m => m.ProductionYear ?? 9999)
            .ToList();
        return new[] { StemOf(movies.Select(m => FolderTitle(m) ?? string.Empty).ToList()), StemOf(movies.Select(m => m.OriginalTitle ?? string.Empty).ToList()) }
            .OfType<string>();
    }

    /// <summary>
    /// Bestimmt den Titel aus dem Ordnernamen „Titel (Jahr)“ (Film: Ordner der Datei, Serie: Serienordner) – bei Radarr/Sonarr der
    /// englische TMDb/TVDB-Titel, unter dem auch ThePosterDB die Poster benennt. Nur wenn das Jahr ±1 passt.
    /// </summary>
    /// <param name="item">Der Film oder die Serie.</param>
    /// <returns>Der Titel ohne Jahr oder null.</returns>
    internal static string? FolderTitle(BaseItem item)
    {
        var dir = item switch
        {
            Series => item.Path,
            Movie => Path.GetDirectoryName(item.Path),
            _ => null,
        };
        if (string.IsNullOrEmpty(dir))
        {
            return null;
        }

        var m = FolderPattern.Match(Path.GetFileName(dir.TrimEnd('/', '\\')));
        if (!m.Success)
        {
            return null;
        }

        var year = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        return item.ProductionYear is int y && Math.Abs(y - year) > 1 ? null : m.Groups[1].Value.Trim();
    }

    // Suchbegriffe: Originaltitel (lateinische Schrift), dann Name – ohne Zusätze wie „(2023)“, „(Original)“, „Filmreihe“.
    // Danach der englische Titel aus dem Ordnernamen (Radarr/Sonarr: „The Lives of Others (2006)“ für „Das Leben der Anderen“, „Spirited Away“
    // für einen japanischen Originaltitel). Sammlungen haben keinen Originaltitel: Nach dem Namen kommt der Stamm der Ordnernamen bzw.
    // Originaltitel ihrer Filme („Der Herr der Ringe Filmreihe“ → „The Lord of the Rings“), weil ThePosterDB meist englisch führt.
    // Die Zusätze kommen nach Originaltitel und Name, damit ein Treffer darüber Vorrang behält; gesucht wird nur, solange nichts passt.
    private static List<string> Terms(BaseItem item)
    {
        var terms = new List<string>();
        if (!string.IsNullOrWhiteSpace(item.OriginalTitle) && LatinTitle.IsMatch(item.OriginalTitle))
        {
            terms.Add(item.OriginalTitle);
        }

        terms.Add(item.Name ?? string.Empty);
        terms = terms.Select(t => Regex.Replace(t, @"\s*\([^)]*\)\s*$", string.Empty)).ToList();
        if (item is BoxSet box)
        {
            terms = terms.SelectMany(SetMapper.StripCollectionVariants).ToList();
            terms.AddRange(CollectionStems(box));
        }
        else if (FolderTitle(item) is string folder)
        {
            terms.Add(folder);
        }

        return terms.Where(t => t.Length > 0).DistinctBy(Matcher.Norm).ToList();
    }

    // Stamm einer Sammlung aus Titeln ihrer Filme (nach Jahr sortiert): gemeinsamer Wortanfang aller Filme („The Gods Must Be Crazy“
    // + „… II“, „Pirates of the Caribbean: …“), mindestens zwei Wörter; sonst der erste Film ohne Untertitel und Folgenummer
    // („Finding Nemo“ aus „Finding Nemo“ + „Finding Dory“). Wörter werden normalisiert verglichen („Boots“ = „Boots:“);
    // nicht lateinische und leere Titel zählen nicht.
    private static string? StemOf(List<string> originalTitles)
    {
        var titles = originalTitles
            .Where(t => !string.IsNullOrWhiteSpace(t) && LatinTitle.IsMatch(t))
            .Select(t => t.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .ToList();
        if (titles.Count == 0)
        {
            return null;
        }

        var first = titles[0];
        var n = 0;
        while (n < first.Length && titles.All(t => t.Length > n && Matcher.Norm(t[n]) == Matcher.Norm(first[n])))
        {
            n++;
        }

        var stem = TrimStem(first.Take(n).ToList());
        if (stem.Count < 2)
        {
            var sub = Array.FindIndex(first, w => w.EndsWith(':') || w is "-" or "–");
            stem = TrimStem(first.Take(sub < 0 ? first.Length : sub + (first[sub].EndsWith(':') ? 1 : 0)).ToList());
        }

        return stem.Count == 0 ? null : string.Join(' ', stem).TrimEnd(':', ',', '-', '–', '&', '.', ' ');
    }

    private static List<string> TrimStem(List<string> words)
    {
        while (words.Count > 0 && (Matcher.Norm(words[^1]).Length == 0 || StemTail.IsMatch(words[^1].TrimEnd(':', ',', '.'))))
        {
            words.RemoveAt(words.Count - 1);
        }

        return words;
    }

    // Für die Auswahl nur Treffer mit Bezug zum Titel: gewählt, per ID gefunden, passender Name, gleiches Jahr (Filme/Serien,
    // ThePosterDB führt manche unter dem englischen Titel) oder mindestens ein gemeinsames Wort außer Füllwörtern.
    private static List<TpdbTitle> Related(List<TpdbTitle> hits, List<TpdbTitle> byId, TpdbTitle? chosen, List<string> terms, BaseItem item)
    {
        var keys = KeyWords(terms);
        return hits.Where(h => h.Id == chosen?.Id
                               || byId.Any(b => b.Id == h.Id)
                               || Fits(h, terms, item.ProductionYear)
                               || (item is not BoxSet && YearFits(h, item.ProductionYear))
                               || KeyWords([SetMapper.StripCollection(h.Name)]).Overlaps(keys))
            .ToList();
    }

    private static HashSet<string> KeyWords(IEnumerable<string> texts) =>
        texts.SelectMany(t => t.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Select(Matcher.Norm)
            .Where(w => w.Length > 1 && !Filler.Contains(w) && !w.All(char.IsAsciiDigit))
            .ToHashSet(StringComparer.Ordinal);

    private static int YearDiff(TpdbTitle h, int? year) =>
        year is int y && int.TryParse(h.Year, NumberStyles.Integer, CultureInfo.InvariantCulture, out var hy) ? Math.Abs(hy - y) : 5;

    private static bool YearFits(TpdbTitle h, int? year) => YearDiff(h, year) <= 1;

    private static bool Fits(TpdbTitle h, List<string> terms, int? year) =>
        terms.Any(t => SetMapper.StripCollectionVariants(h.Name).Any(n => Matcher.Norm(t) == Matcher.Norm(n)))
        && (year is null || YearFits(h, year) || h.Year == "N/A");
}
