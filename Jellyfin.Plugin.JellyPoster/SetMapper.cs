using System.Globalization;
using System.Text.RegularExpressions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;

namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Ordnet die Poster eines ThePosterDB-Sets den Elementen einer Gruppe zu (Serienposter, Staffeln, Sammlungsposter, Filme).
/// Im Kontext der Gruppe: Poster mit dem Namen des ThePosterDB-Titels gehören zur Gruppe selbst (auch wenn Jellyfin den Titel
/// anders nennt, z. B. „Die Simpsons“), alles andere läuft über den Bibliotheksabgleich und – bei Sammlungen – Name + Jahr.
/// </summary>
internal static class SetMapper
{
    /// <summary>
    /// Der Zusatz von Sammlungsnamen: „Matrix Collection“, „Star Trek TV Collection“, „Der Herr der Ringe Filmreihe“.
    /// </summary>
    internal static readonly Regex CollectionSuffix = new(@"\s*(?:-\s*)?(?:(?:TV|Film|Movie|Filme|Serien)\s+)?(?:Collection|Sammlung|Filmreihe)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // Nur das letzte Wort des Zusatzes – für Namen wie „Scary Movie Filmreihe“, in denen „Movie“ zum Titel gehört.
    private static readonly Regex CollectionWord = new(@"\s*(?:-\s*)?(?:Collection|Sammlung|Filmreihe)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex FilePattern = new(@"^(.+?) \((\d{4})\)(?: - (Season (\d+)|Specials))?$", RegexOptions.Compiled);

    /// <summary>
    /// Ordnet jedem Element der Gruppe das erste passende Poster des Sets zu.
    /// </summary>
    /// <param name="cards">Die Poster des Sets.</param>
    /// <param name="g">Die Gruppe.</param>
    /// <param name="tpdbName">Der Name des ThePosterDB-Titels der Gruppe.</param>
    /// <param name="tpdbYear">Das Jahr des ThePosterDB-Titels.</param>
    /// <param name="matcher">Der Bibliotheksabgleich.</param>
    /// <param name="seasons">Die Staffel-Zählung (<c>null</c> = gleiche Zählung angenommen).</param>
    /// <returns>Element-ID → Poster.</returns>
    public static Dictionary<Guid, TpdbCard> Map(IEnumerable<TpdbCard> cards, PosterGroup g, string? tpdbName, string? tpdbYear, Matcher matcher, SeasonCheck? seasons = null)
    {
        seasons ??= SeasonCheck.None;
        var result = new Dictionary<Guid, TpdbCard>();
        var seasonCards = new Dictionary<int, TpdbCard>();
        foreach (var c in cards)
        {
            var (m, tpdbSeason) = Classify(c, g, tpdbName, tpdbYear, matcher);
            if (tpdbSeason is int n)
            {
                seasonCards.TryAdd(n, c);
            }
            else if (m is not null)
            {
                result.TryAdd(m.Item.Id, c);
            }
        }

        // Staffeln über die Zählung: Jellyfin-Staffel → ThePosterDB-Staffel → Poster.
        foreach (var m in g.Members.Where(m => m.Item is Season { IndexNumber: not null }))
        {
            if (seasons.ToTpdb(((Season)m.Item).IndexNumber!.Value) is int t && seasonCards.TryGetValue(t, out var c))
            {
                result.TryAdd(m.Item.Id, c);
            }
        }

        return result;
    }

    /// <summary>
    /// Bestimmt die zu prüfenden Elemente: alle außer Specials (die fehlen in vielen Sets und zählen nicht als Lücke).
    /// </summary>
    /// <param name="g">Die Gruppe.</param>
    /// <returns>Die Elemente.</returns>
    public static List<PosterMember> Needed(PosterGroup g) => g.Members.Where(m => !m.Specials).ToList();

    /// <summary>
    /// Bestimmt, wie gut eine Zuordnung die Gruppe abdeckt.
    /// </summary>
    /// <param name="map">Die Zuordnung Element → Poster.</param>
    /// <param name="g">Die Gruppe.</param>
    /// <returns>Die Abdeckung.</returns>
    public static SetCoverage Coverage(Dictionary<Guid, TpdbCard> map, PosterGroup g)
    {
        var needed = Needed(g);
        var missing = needed.Where(m => !map.ContainsKey(m.Item.Id)).Select(m => m.Label).ToList();
        return new SetCoverage(needed.Count - missing.Count, needed.Count, missing);
    }

    /// <summary>
    /// Bestimmt, ob ein Poster für einen eigenen Titel steht (Film, Serie, Sammlung) – nicht für eine Staffel oder die Specials.
    /// </summary>
    /// <param name="c">Das Poster.</param>
    /// <returns><c>true</c> bei einem Titelposter.</returns>
    internal static bool IsTitleCard(TpdbCard c)
    {
        ArgumentNullException.ThrowIfNull(c);
        return c.Type is "movie" or "show" or "collection" && !FilePattern.Match(c.Title).Groups[3].Success;
    }

    /// <summary>
    /// Entfernt den Sammlungszusatz aus einem Namen.
    /// </summary>
    /// <param name="name">Der Name.</param>
    /// <returns>Der Name ohne Zusatz.</returns>
    internal static string StripCollection(string name) => CollectionSuffix.Replace(name.Trim(), string.Empty);

    /// <summary>
    /// Liefert einen Namen ohne Sammlungszusatz: ohne den ganzen Zusatz („Star Trek TV Collection“ → „Star Trek“) und, falls
    /// das etwas anderes ergibt, nur ohne das letzte Wort („Scary Movie Filmreihe“ → „Scary Movie“).
    /// </summary>
    /// <param name="name">Der Name.</param>
    /// <returns>Eine oder zwei Fassungen ohne Zusatz.</returns>
    internal static IEnumerable<string> StripCollectionVariants(string name)
    {
        var full = StripCollection(name);
        var word = CollectionWord.Replace(name.Trim(), string.Empty);
        return word == full ? [full] : [full, word];
    }

    // Element der Gruppe, zu dem das Poster gehört – bei Staffel-Postern dieser Serie stattdessen die ThePosterDB-Staffelnummer.
    private static (PosterMember? Member, int? TpdbSeason) Classify(TpdbCard c, PosterGroup g, string? tpdbName, string? tpdbYear, Matcher matcher)
    {
        var f = FilePattern.Match(c.Title.Trim());
        if (g.Item is Series && f.Success && (f.Groups[4].Success || f.Groups[3].Value == "Specials"))
        {
            var n = f.Groups[4].Success ? int.Parse(f.Groups[4].Value, CultureInfo.InvariantCulture) : 0;
            var ofThis = (tpdbName is not null && SameName(f.Groups[1].Value, tpdbName)
                          && YearClose(int.Parse(f.Groups[2].Value, CultureInfo.InvariantCulture), tpdbYear))
                         || (matcher.Match(c.Title.Trim() + ".jpg") is { YearMismatch: false, Group: BaseItem mg } && mg.Id.Equals(g.Item.Id));
            return ofThis ? (null, n) : (null, null);
        }

        return (MemberFor(c, g, tpdbName, tpdbYear, matcher), null);
    }

    private static PosterMember? MemberFor(TpdbCard c, PosterGroup g, string? tpdbName, string? tpdbYear, Matcher matcher)
    {
        var t = c.Title.Trim();
        var f = FilePattern.Match(t);
        var hit = matcher.Match(t + ".jpg").Target;

        // Sammlungsposter („The Matrix Collection“, Typ collection).
        if (c.Type == "collection" || (!f.Success && CollectionSuffix.IsMatch(t)))
        {
            if (g.Item is not BoxSet)
            {
                return null;
            }

            // ThePosterDB-Titel der Sammlung oder der Name in Jellyfin („Star Trek TV Collection“ ↔ Sammlung „Star Trek“).
            return (hit is not null && hit.Id.Equals(g.Item.Id))
                   || (tpdbName is not null && SameCollection(t, tpdbName))
                   || CollectionNames(g).Any(n => !string.IsNullOrWhiteSpace(n) && SameCollection(t, n!))
                ? g.Members[0]
                : null;
        }

        if (!f.Success)
        {
            return null;
        }

        var title = f.Groups[1].Value;
        var year = int.Parse(f.Groups[2].Value, CultureInfo.InvariantCulture);
        int? season = f.Groups[4].Success ? int.Parse(f.Groups[4].Value, CultureInfo.InvariantCulture) : f.Groups[3].Value == "Specials" ? 0 : null;

        // Poster dieses ThePosterDB-Titels → die Gruppe selbst bzw. ihre Staffel.
        var thisTitle = tpdbName is not null && SameName(title, tpdbName) && YearClose(year, tpdbYear);
        if (thisTitle && g.Item is Series or Movie)
        {
            if (season is int n)
            {
                return g.Item is Series ? g.Members.FirstOrDefault(m => m.Item is Season s && s.IndexNumber == n) : null;
            }

            return g.Members[0];
        }

        // Bibliotheksabgleich (Name + Jahr, Aliase); ein anderer Titel der Bibliothek gehört nicht zur Gruppe – kein weiterer Versuch.
        if (hit is not null)
        {
            return g.Members.FirstOrDefault(x => x.Item.Id.Equals(hit.Id));
        }

        // Filme/Serien einer Sammlung: Jahr ±1 und ein Name enthält den anderen („Ring (1998)“ ↔ „Ring - Das Original“).
        if (g.Item is BoxSet && season is null)
        {
            var nt = Matcher.Norm(title);
            var cands = g.Members.Skip(1).Where(x => x.Item.ProductionYear is int py && Math.Abs(py - year) <= 1
                && nt.Length >= 3 && Names(x).Any(n => n.Contains(nt, StringComparison.Ordinal) || nt.Contains(n, StringComparison.Ordinal))).ToList();
            return cands.Count == 1 ? cands[0] : null;
        }

        return null;
    }

    private static string?[] CollectionNames(PosterGroup g) =>
        [g.Item.Name, g.Item.OriginalTitle, .. g.Item is BoxSet box ? TpdbFinder.CollectionStems(box) : []];

    private static IEnumerable<string> Names(PosterMember m) =>
        new[] { m.Item.Name, m.Item.OriginalTitle, TpdbFinder.FolderTitle(m.Item) }.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => Matcher.Norm(n!)).Where(n => n.Length >= 3);

    private static bool SameName(string a, string b) => Matcher.Norm(a) == Matcher.Norm(b) && Matcher.Norm(a).Length > 0;

    private static bool SameCollection(string a, string b) =>
        StripCollectionVariants(a).Any(x => StripCollectionVariants(b).Any(y => SameName(x, y)));

    private static bool YearClose(int year, string? tpdbYear) =>
        !int.TryParse(tpdbYear, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ty) || Math.Abs(ty - year) <= 1;
}
