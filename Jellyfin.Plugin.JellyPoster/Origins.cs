using System.Globalization;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Bestimmt für Serien, Sammlungen und Filme, woher ihre Poster stammen (Grundlage für Bibliothek, Vorschläge und Staffel-Automatik).
/// </summary>
public sealed class Origins
{
    private readonly PosterService _svc;
    private readonly ILibraryManager _libraryManager;

    /// <summary>
    /// Initialisiert eine neue Instanz der <see cref="Origins"/> Klasse.
    /// </summary>
    /// <param name="svc">Der Poster-Dienst.</param>
    /// <param name="libraryManager">Die Bibliotheksverwaltung.</param>
    public Origins(PosterService svc, ILibraryManager libraryManager)
    {
        _svc = svc;
        _libraryManager = libraryManager;
    }

    /// <summary>
    /// Bestimmt alle Serien, Sammlungen (mit Inhalt) und Filme.
    /// </summary>
    /// <param name="movies">Ein Wert, der angibt, ob einzelne Filme dazugehören.</param>
    /// <returns>Die Gruppen.</returns>
    internal List<PosterGroup> Compute(bool movies = true)
    {
        var records = _svc.State.All();
        var legacy = new List<KeyValuePair<Guid, ItemImageInfo>>();
        var groups = new List<PosterGroup>();
        _svc.Matcher.PreloadSeasons();
        foreach (var series in _libraryManager.GetItemList(new InternalItemsQuery
                 {
                     IncludeItemTypes = [BaseItemKind.Series],
                     Recursive = true,
                     IsVirtualItem = false,
                 }).OfType<Series>())
        {
            groups.Add(ForSeries(series, records, legacy));
        }

        foreach (var box in _libraryManager.GetItemList(new InternalItemsQuery
                 {
                     IncludeItemTypes = [BaseItemKind.BoxSet],
                     Recursive = true,
                 }).OfType<BoxSet>())
        {
            var g = ForBoxSet(box, records, legacy);
            if (g.Members.Count > 1)
            {
                groups.Add(g);
            }
        }

        if (movies)
        {
            foreach (var movie in _libraryManager.GetItemList(new InternalItemsQuery
                     {
                         IncludeItemTypes = [BaseItemKind.Movie],
                         Recursive = true,
                         IsVirtualItem = false,
                     }).OfType<Movie>())
            {
                groups.Add(ForMovie(movie, records, legacy));
            }
        }

        _svc.State.Backfill(legacy);
        return groups;
    }

    /// <summary>
    /// Bestimmt die Gruppe zu einem Element: Staffel oder Folge → ihre Serie, sonst Serie, Sammlung oder Film selbst.
    /// </summary>
    /// <param name="item">Das Element.</param>
    /// <returns>Die Gruppe oder <c>null</c> bei anderen Elementarten.</returns>
    internal PosterGroup? For(BaseItem item)
    {
        var records = _svc.State.All();
        var legacy = new List<KeyValuePair<Guid, ItemImageInfo>>();
        var g = item switch
        {
            Season s when s.Series is Series se => ForSeries(se, records, legacy),
            Episode e when e.Series is Series se => ForSeries(se, records, legacy),
            Series se => ForSeries(se, records, legacy),
            BoxSet b => ForBoxSet(b, records, legacy),
            Movie m => ForMovie(m, records, legacy),
            _ => null,
        };
        _svc.State.Backfill(legacy);
        return g;
    }

    private static PosterGroup ForBoxSet(BoxSet box, Dictionary<Guid, AppliedRecord> records, List<KeyValuePair<Guid, ItemImageInfo>> legacy)
    {
        var members = new List<PosterMember> { new() { Item = box, Role = MemberRole.CollectionPoster } };

        // Filme – bei selbst angelegten Serien-Sammlungen (mehrere Serien eines Franchise) die Serienposter.
        members.AddRange(box.GetLinkedChildren().Where(m => m is Movie or Series && !m.IsVirtualItem)
            .OrderBy(m => m.ProductionYear ?? 9999).ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .Select(m => new PosterMember { Item = m, Role = MemberRole.Part, Name = m.Name + (m.ProductionYear is int y ? string.Create(CultureInfo.InvariantCulture, $" ({y})") : string.Empty) }));
        return Build(box, "Sammlung", members, records, legacy);
    }

    private static PosterGroup ForMovie(Movie movie, Dictionary<Guid, AppliedRecord> records, List<KeyValuePair<Guid, ItemImageInfo>> legacy) =>
        Build(movie, "Film", [new() { Item = movie, Role = MemberRole.MoviePoster }], records, legacy);

    private static PosterGroup Build(BaseItem item, string kind, List<PosterMember> members, Dictionary<Guid, AppliedRecord> records, List<KeyValuePair<Guid, ItemImageInfo>> legacy)
    {
        foreach (var m in members)
        {
            if (!records.TryGetValue(m.Item.Id, out var rec))
            {
                continue;
            }

            var info = m.Item.GetImageInfo(ImageType.Primary, 0);
            var still = rec.StillApplied(info);
            if (still == false)
            {
                m.Replaced = true;   // nach dem Setzen in Jellyfin ersetzt – gewollt anders, keine Lücke
                continue;
            }

            if (still is null && info is not null)
            {
                legacy.Add(new KeyValuePair<Guid, ItemImageInfo>(m.Item.Id, info));
            }

            m.Covered = true;
            m.Creator = rec.CreatorName();
            m.PackName = rec.PackName;
            m.At = rec.At;
        }

        var g = new PosterGroup { Item = item, Kind = kind, Members = members };
        var top = members.Where(m => m.Creator is not null)
            .GroupBy(m => m.Creator!, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(x => x.Count())
            .FirstOrDefault();
        if (top is not null)
        {
            g.Origin = top.First().Creator;
            g.OriginSet = top.GroupBy(m => m.PackName, StringComparer.Ordinal).OrderByDescending(x => x.Count()).First().Key;
            g.Since = top.Where(m => m.At is not null).Select(m => m.At!.Value).DefaultIfEmpty(DateTime.UtcNow).Min();
        }

        return g;
    }

    private PosterGroup ForSeries(Series series, Dictionary<Guid, AppliedRecord> records, List<KeyValuePair<Guid, ItemImageInfo>> legacy)
    {
        var members = new List<PosterMember> { new() { Item = series, Role = MemberRole.SeriesPoster } };
        members.AddRange(_svc.Matcher.Seasons(series).OrderBy(kv => kv.Key)
            .Select(kv => new PosterMember
            {
                Item = kv.Value,
                Role = MemberRole.Season,
                SeasonNumber = kv.Key,
            }));
        return Build(series, "Serie", members, records, legacy);
    }
}
