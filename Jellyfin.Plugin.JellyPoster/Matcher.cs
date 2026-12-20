using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Ordnet Dateinamen im ThePosterDB-Schema („Titel (Jahr).jpg“, „Titel (Jahr) - Season 2.jpg“, „… - Specials.jpg“,
/// „Reihe Collection.jpg“) Jellyfin-Elementen zu.
/// </summary>
public sealed class Matcher
{
    private static readonly Regex FilePattern = new(@"^(.+?) \((\d{4})\)(?: - (Season (\d+)|Specials))?$", RegexOptions.Compiled);
    private static readonly Regex Fractions = new("[½⅓¼¾⅔]", RegexOptions.Compiled);
    private static readonly Regex MarvelPrefix = new(@"^marvel'?s\s+", RegexOptions.Compiled);
    private static readonly Regex NonAlnum = new("[^a-z0-9]", RegexOptions.Compiled);
    private static readonly Regex TitleSuffix = new(@"\s*\((\d{4}|US|UK)\)\s*$", RegexOptions.Compiled);

    // Für den lockeren Vergleich von Sammlungen (letzter Versuch, nur bei eindeutigem Treffer): ThePosterDB schreibt öfter
    // „The Complete“ vor „Collection“ („Star Wars: The Complete Collection“) und ein „The“ davor („The Matrix Collection“ ↔
    // „Matrix“). Zusätze in Klammern zählen bewusst weiter: „X (Spin-off)“ ist eine andere Reihe als „X“.
    private static readonly Regex Complete = new(@"[\s:–-]*(?:the\s+)?complete$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex LeadingThe = new(@"^(?:marvel'?s\s+)?the\s+", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private readonly ILibraryManager _libraryManager;
    private readonly object _lock = new();
    private Dictionary<string, List<BaseItem>>? _index;
    private Dictionary<string, List<BaseItem>> _extra = [];
    private Dictionary<string, List<BaseItem>> _loose = [];
    private Dictionary<Guid, Dictionary<int, Season>> _seasons = [];
    private DateTime _built;

    /// <summary>
    /// Initialisiert eine neue Instanz der <see cref="Matcher"/> Klasse.
    /// </summary>
    /// <param name="libraryManager">Die Bibliotheksverwaltung.</param>
    public Matcher(ILibraryManager libraryManager)
    {
        _libraryManager = libraryManager;
    }

    /// <summary>
    /// Normalisiert einen Titel für den Vergleich: ohne Akzente, Nicht-ASCII, Satzzeichen und „Marvel's“, kleingeschrieben.
    /// </summary>
    /// <param name="s">Der Titel.</param>
    /// <returns>Der Vergleichsschlüssel.</returns>
    [SuppressMessage("Globalization", "CA1308:Zeichenfolgen in Großbuchstaben normalisieren", Justification = "Vergleichsschlüssel, keine Sicherheitsentscheidung; Muster, Aliase und Korrekturen sind kleingeschrieben.")]
    internal static string Norm(string s)
    {
        s = Fractions.Replace(s, string.Empty);
        var sb = new StringBuilder();
        foreach (var c in s.Normalize(NormalizationForm.FormKD))
        {
            if (c < 128)
            {
                sb.Append(c);
            }
        }

        s = MarvelPrefix.Replace(sb.ToString().ToLowerInvariant(), string.Empty).Replace('&', ' ');
        s = NonAlnum.Replace(s, string.Empty);
        return s.Replace("shippden", "shippuden", StringComparison.Ordinal).Replace("pokmon", "pokemon", StringComparison.Ordinal);
    }

    /// <summary>
    /// Verwirft den Bibliotheksindex (beim nächsten Abgleich neu aufgebaut).
    /// </summary>
    internal void Invalidate()
    {
        lock (_lock)
        {
            _index = null;
            _extra = [];
            _seasons = [];
        }
    }

    /// <summary>
    /// Ordnet einen Dateinamen bzw. Poster-Titel im ThePosterDB-Schema einem Element zu.
    /// </summary>
    /// <param name="fileName">Der Dateiname („Titel (Jahr) - Season 2.jpg“).</param>
    /// <returns>Das Ergebnis der Zuordnung.</returns>
    internal MatchResult Match(string fileName)
    {
        var f = Regex.Replace(fileName, @"\.(png|jpe?g|webp)$", string.Empty, RegexOptions.IgnoreCase);
        var m = FilePattern.Match(f);
        var r = new MatchResult();
        if (f.EndsWith("collection", StringComparison.OrdinalIgnoreCase) || !m.Success)
        {
            r.ParsedTitle = f;
            var box = Find(f, null, BaseItemKind.BoxSet, false);
            if (box is null)
            {
                r.Reason = "no matching collection";
                return r;
            }

            r.Kind = "BoxSet";
            r.Target = r.Group = box;
            return r;
        }

        var title = m.Groups[1].Value;
        var year = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        var seasonPart = m.Groups[4].Success ? int.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture) : (int?)null;
        var specials = m.Groups[3].Value == "Specials";
        r.ParsedTitle = title;
        r.ParsedYear = year;

        BaseItem? it;
        if (seasonPart is not null || specials)
        {
            // Film und Serie gleichen Namens (ein Film und eine spätere Serie dazu): Staffeldateien nur gegen Serien.
            it = Find(title, year, BaseItemKind.Series, false);
        }
        else
        {
            it = Find(title, year, BaseItemKind.Movie, true) ?? Find(title, year, BaseItemKind.Series, true)
                 ?? Find(title, year, BaseItemKind.Movie, false) ?? Find(title, year, BaseItemKind.Series, false);
        }

        if (it is null)
        {
            r.Reason = "not in the library";
            return r;
        }

        // Strenge Jahresprüfung wie poster_import.py (Daredevil 2003 ≠ Netflix-Serie).
        if (it.ProductionYear is not int jy || Math.Abs(jy - year) > 1)
        {
            var jahr = it.ProductionYear?.ToString(CultureInfo.InvariantCulture) ?? "no year";
            r.Reason = $"year does not match ({it.Name}: {jahr})";
            r.Group = it;
            r.YearMismatch = true;
            return r;
        }

        r.Group = it;
        if (it is Series series && (seasonPart is not null || specials))
        {
            var n = specials ? 0 : seasonPart!.Value;
            r.SeasonNumber = n;
            var season = GetSeason(series, n);
            if (season is null)
            {
                r.Reason = n == 0 ? "show has no specials" : string.Create(CultureInfo.InvariantCulture, $"season {n} not in the library");
                return r;
            }

            r.Kind = "Season";
            r.Target = season;
            return r;
        }

        r.Kind = it is Series ? "Series" : "Movie";
        r.Target = it;
        return r;
    }

    /// <summary>
    /// Holt eine Staffel einer Serie.
    /// </summary>
    /// <param name="series">Die Serie.</param>
    /// <param name="number">Die Staffelnummer (0 = Specials).</param>
    /// <returns>Die Staffel oder <c>null</c>.</returns>
    internal Season? GetSeason(Series series, int number) => Seasons(series).GetValueOrDefault(number);

    /// <summary>
    /// Lädt die Staffeln aller Serien mit einer einzigen Abfrage in den Zwischenspeicher – für die Gesamtübersicht,
    /// statt je Serie eine eigene Abfrage. Serien ohne Eintrag fragt <see cref="Seasons"/> weiterhin einzeln ab.
    /// </summary>
    internal void PreloadSeasons()
    {
        lock (_lock)
        {
            if (_seasons.Count > 0)
            {
                return;
            }

            foreach (var s in _libraryManager.GetItemList(new InternalItemsQuery
                     {
                         IncludeItemTypes = [BaseItemKind.Season],
                         Recursive = true,
                         IsVirtualItem = false,
                     }).OfType<Season>())
            {
                if (s.IndexNumber is not int i || s.ParentId.Equals(Guid.Empty))
                {
                    continue;
                }

                if (!_seasons.TryGetValue(s.ParentId, out var map))
                {
                    map = new Dictionary<int, Season>();
                    _seasons[s.ParentId] = map;
                }

                map.TryAdd(i, s);
            }
        }
    }

    /// <summary>
    /// Holt die vorhandenen Staffeln einer Serie (zwischengespeichert).
    /// </summary>
    /// <param name="series">Die Serie.</param>
    /// <returns>Staffelnummer → Staffel.</returns>
    internal IReadOnlyDictionary<int, Season> Seasons(Series series)
    {
        lock (_lock)
        {
            if (!_seasons.TryGetValue(series.Id, out var map))
            {
                map = new Dictionary<int, Season>();
                var list = _libraryManager.GetItemList(new InternalItemsQuery
                {
                    ParentId = series.Id,
                    IncludeItemTypes = [BaseItemKind.Season],
                    IsVirtualItem = false,
                });
                foreach (var s in list.OfType<Season>())
                {
                    if (s.IndexNumber is int i && !map.ContainsKey(i))
                    {
                        map[i] = s;
                    }
                }

                _seasons[series.Id] = map;
            }

            return map;
        }
    }

    private static Dictionary<string, string> ParseAliases(string text)
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            var i = line.IndexOf('=', StringComparison.Ordinal);
            if (i <= 0)
            {
                continue;
            }

            var k = Norm(line[..i]);
            var v = Norm(line[(i + 1)..]);
            if (k.Length > 0 && v.Length > 0)
            {
                d[k] = v;
            }
        }

        return d;
    }

    // Nur die eigenen Aliase aus den Einstellungen – eingebaute gibt es nicht (Titel werden über Ordnernamen, Stämme und den
    // lockeren Vergleich gefunden).
    private static Dictionary<string, string> Aliases() => ParseAliases(JellyPosterPlugin.Instance?.Configuration.Aliases ?? string.Empty);

    // Lockerer Schlüssel einer Sammlung: ohne „The“ am Anfang (auch nach „Marvel's“).
    private static string Loose(string s) => Norm(LeadingThe.Replace(s.Trim(), string.Empty));

    // Im Zweitindex zählt eine Sammlung nur, wenn ihr Stamm eindeutig ist („Spider-Man“ für zwei Spider-Man-Reihen → keine).
    private static BaseItem? Find(Dictionary<string, List<BaseItem>> idx, string title, int? year, BaseItemKind kind, bool strict, bool unique)
    {
        var aliases = Aliases();
        var n = Norm(title);
        List<BaseItem> Get(string k) => idx.TryGetValue(k, out var l) ? l : [];

        if (kind == BaseItemKind.BoxSet)
        {
            var n2 = aliases.GetValueOrDefault(n + "collection") ?? aliases.GetValueOrDefault(n) ?? n.Replace("collection", string.Empty, StringComparison.Ordinal);
            var alt = Norm(Regex.Replace(title, " Collection$", string.Empty, RegexOptions.IgnoreCase));
            var boxes = Get(n2).Concat(Get(alt)).Where(i => i is BoxSet).Distinct().ToList();
            return unique && boxes.Count > 1 ? null : boxes.FirstOrDefault();
        }

        n = aliases.GetValueOrDefault(n) ?? n;
        var c = Get(n).Where(i => i.GetBaseItemKind() == kind).ToList();
        if (year is int y)
        {
            var cj = c.FirstOrDefault(i => i.ProductionYear is int py && Math.Abs(py - y) <= 1);
            if (cj is not null)
            {
                return cj;
            }

            if (strict)
            {
                return null;
            }
        }

        return c.Count == 1 ? c[0] : null;
    }

    // Letzter Versuch, nur für Sammlungen und nur mit eindeutigem Treffer: ohne „The Complete“ und ohne „The“ vorn. Filme und
    // Serien gehen nie locker – dort ordnete „The“ + Jahr ±1 eine Serie von 2013 dem gleichnamigen Film von 2012 zu.
    private static BaseItem? FindLoose(Dictionary<string, List<BaseItem>> loose, string title, BaseItemKind kind)
    {
        if (kind != BaseItemKind.BoxSet)
        {
            return null;
        }

        var boxes = SetMapper.StripCollectionVariants(title)
            .Select(t => Loose(Complete.Replace(t, string.Empty)))
            .Where(k => k.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .SelectMany(k => loose.TryGetValue(k, out var l) ? l : [])
            .Distinct()
            .ToList();
        return boxes.Count == 1 ? boxes[0] : null;
    }

    [SuppressMessage("Globalization", "CA1308:Zeichenfolgen in Großbuchstaben normalisieren", Justification = "Vergleichsschlüssel wie in Norm, keine Sicherheitsentscheidung.")]
    private (Dictionary<string, List<BaseItem>> Main, Dictionary<string, List<BaseItem>> Extra, Dictionary<string, List<BaseItem>> Loose) Index()
    {
        lock (_lock)
        {
            if (_index is not null && DateTime.UtcNow - _built < TimeSpan.FromMinutes(2))
            {
                return (_index, _extra, _loose);
            }

            var idx = new Dictionary<string, List<BaseItem>>(StringComparer.Ordinal);
            var extra = new Dictionary<string, List<BaseItem>>(StringComparer.Ordinal);
            var loose = new Dictionary<string, List<BaseItem>>(StringComparer.Ordinal);
            static void Add(Dictionary<string, List<BaseItem>> d, string key, BaseItem item)
            {
                if (key.Length == 0)
                {
                    return;
                }

                if (!d.TryGetValue(key, out var l))
                {
                    d[key] = l = [];
                }

                if (!l.Contains(item))
                {
                    l.Add(item);
                }
            }

            void AddAll(Dictionary<string, List<BaseItem>> d, IEnumerable<string> titles, BaseItem item)
            {
                foreach (var t in titles)
                {
                    Add(d, Norm(t), item);

                    // „Titel (2023)“, „Titel (US)“: auch ohne Zusatz auffindbar, die Jahresprüfung trennt die Fassungen.
                    var t2 = TitleSuffix.Replace(t, string.Empty);
                    if (t2 != t)
                    {
                        Add(d, Norm(t2), item);
                    }

                    // TPDb-Dateinamen lassen Umlaute ganz weg („Mnner“): zusätzlich ohne Nicht-ASCII-Buchstaben.
                    Add(d, NonAlnum.Replace(t.ToLowerInvariant(), string.Empty), item);
                    Add(d, NonAlnum.Replace(t2.ToLowerInvariant(), string.Empty), item);
                }
            }

            var items = _libraryManager.GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = [BaseItemKind.Movie, BaseItemKind.Series, BaseItemKind.BoxSet],
                Recursive = true,
                IsVirtualItem = false,
            });
            foreach (var i in items)
            {
                var titles = new HashSet<string>(StringComparer.Ordinal) { i.Name ?? string.Empty };
                titles.Add(string.IsNullOrEmpty(i.OriginalTitle) ? i.Name ?? string.Empty : i.OriginalTitle);

                // Sammlungen heißen wie bei TMDb („Bad Boys Filmreihe“, „Ali G Collection“): auch ohne Zusatz, wie ThePosterDB-Dateinamen nach „Collection“.
                if (i is BoxSet)
                {
                    titles.UnionWith(titles.SelectMany(SetMapper.StripCollectionVariants).ToList());
                }

                AddAll(idx, titles, i);

                // Zweitindex, nur wenn Name und Originaltitel nichts finden: englischer Titel aus dem Ordner (Radarr/Sonarr) – so heißen
                // die Poster auf ThePosterDB („The Lives of Others (2006)“ = „Das Leben der Anderen“); Sammlungen über die Stämme ihrer
                // Filme („The Lord of the Rings Collection“ = „Der Herr der Ringe Filmreihe“).
                List<string> more = i is BoxSet box ? TpdbFinder.CollectionStems(box).ToList()
                    : TpdbFinder.FolderTitle(i) is string folder ? [folder] : [];
                AddAll(extra, more, i);

                // Index für den lockeren Vergleich (nur Sammlungen) aus allen ihren Namen.
                if (i is BoxSet)
                {
                    foreach (var t in titles.Concat(more))
                    {
                        Add(loose, Loose(t), i);
                    }
                }
            }

            _index = idx;
            _extra = extra;
            _loose = loose;
            _seasons = [];
            _built = DateTime.UtcNow;
            return (idx, extra, loose);
        }
    }

    private BaseItem? Find(string title, int? year, BaseItemKind kind, bool strict)
    {
        var (main, extra, loose) = Index();
        return Find(main, title, year, kind, strict, false) ?? Find(extra, title, year, kind, strict, true) ?? FindLoose(loose, title, kind);
    }
}
