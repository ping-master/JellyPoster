using System.Net;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Setzt die gewählten Poster eines ThePosterDB-Sets auf die Teile eines Titels (wie der Klick auf „Download“) – gemeinsam für
/// „Alle anwenden“ und die Hintergrundaufträge (<see cref="ApplyJobs"/>).
/// </summary>
public sealed class PosterApplier
{
    private readonly TpdbClient _tpdb;
    private readonly PosterService _svc;
    private readonly Origins _origins;
    private readonly SeasonMaps _maps;
    private readonly SetArchives _archives;
    private readonly ILibraryManager _libraryManager;
    private readonly ILogger<PosterApplier> _logger;

    /// <summary>
    /// Initialisiert eine neue Instanz der <see cref="PosterApplier"/> Klasse.
    /// </summary>
    /// <param name="tpdb">Der ThePosterDB-Zugang.</param>
    /// <param name="svc">Der Poster-Dienst.</param>
    /// <param name="origins">Die Herkunft der Poster.</param>
    /// <param name="maps">Die gespeicherten Staffel-Zuordnungen.</param>
    /// <param name="archives">Die Set-ZIPs.</param>
    /// <param name="libraryManager">Die Bibliotheksverwaltung.</param>
    /// <param name="logger">Der Logger.</param>
    public PosterApplier(TpdbClient tpdb, PosterService svc, Origins origins, SeasonMaps maps, SetArchives archives, ILibraryManager libraryManager, ILogger<PosterApplier> logger)
    {
        _tpdb = tpdb;
        _svc = svc;
        _origins = origins;
        _maps = maps;
        _archives = archives;
        _libraryManager = libraryManager;
        _logger = logger;
    }

    /// <summary>
    /// Lädt die gewählten Poster eines Sets und setzt sie auf die Teile des Titels. Ein einmal geladenes Poster wird immer fertig
    /// gesetzt und gemerkt, auch wenn <paramref name="ct"/> währenddessen abbricht. Viele Poster eines Sets kommen aus dem Set-ZIP
    /// (ein Download statt vieler, <see cref="SetArchives"/>).
    /// </summary>
    /// <param name="itemId">Die ID des Titels (Serie, Film oder Sammlung).</param>
    /// <param name="setId">Die Set-ID.</param>
    /// <param name="titleId">Die ThePosterDB-Titel-ID (für Staffel-Zählung und Namen); <c>null</c> = ohne.</param>
    /// <param name="posterIds">Die zu setzenden Poster-IDs.</param>
    /// <param name="ct">Das Abbruch-Token (nur Server-Ende, nicht der Browser).</param>
    /// <param name="zipSets">Sets, deren ZIP auf jeden Fall geladen wird (ein Auftrag zählt über alle Titel); sonst entscheidet dieser Titel allein.</param>
    /// <returns>Gesetzte Poster und Fehler je Element.</returns>
    /// <exception cref="InvalidOperationException">Der Titel ist nicht mehr in der Bibliothek oder der Server nicht angemeldet.</exception>
    internal async Task<ApplyOutcome> ApplySetAsync(Guid itemId, string setId, string? titleId, IReadOnlyCollection<string> posterIds, CancellationToken ct, IReadOnlySet<string>? zipSets = null)
    {
        var item = _libraryManager.GetItemById(itemId);
        var g = (item is null ? null : _origins.For(item)) ?? throw new InvalidOperationException(Localizer.T("err.itemGone"));
        var s = _tpdb.Session;
        if (s.LoggedInAs is null)
        {
            throw new InvalidOperationException(Localizer.T("err.loginToDownload"));
        }

        string? name = null, year = null;
        var check = SeasonCheck.None;
        if (titleId is not null)
        {
            var p = await s.TitlePageAsync(titleId, 1, null, ct, "Likes").ConfigureAwait(false);
            (name, year, check) = (p.Name, p.Year, SeasonCheck.For(g, p, titleId, _maps));
        }

        var set = await s.SetAsync(setId, false, ct).ConfigureAwait(false);
        var map = SetMapper.Map(set.Posters, g, name, year, _svc.Matcher, check);
        var wanted = posterIds.ToHashSet(StringComparer.Ordinal);
        var uploader = set.Uploader ?? set.Posters.FirstOrDefault()?.Uploader;
        var todo = map.Where(kv => wanted.Contains(kv.Value.PosterId)).OrderBy(kv => kv.Value.Page).ToList();
        var plan = SetArchives.Plan(set, todo.Select(kv => kv.Value.PosterId));
        if (zipSets is not null)
        {
            plan.UnionWith(zipSets);
        }

        var source = new SetPosterSource(_archives, s, set, plan, _logger);
        var ok = 0;
        var throttled = false;
        var errors = new List<ApplyError>();
        foreach (var (memberId, card) in todo)
        {
            var member = g.Members.First(m => m.Item.Id.Equals(memberId));
            try
            {
                var data = await source.GetAsync(card, ct).ConfigureAwait(false);
                await _svc.ApplyBytesAsync(member.Item, data, uploader, $"{set.Title} – {uploader}", "tpdb:" + setId, card.Title, ct).ConfigureAwait(false);
                ok++;
            }
            catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests)
            {
                // ThePosterDB bremst auch nach den Pausen noch: aufhören statt im Minutentakt weiterzufragen.
                _logger.SetPosterFailed(ex, card.Title, setId);
                errors.Add(new ApplyError(member.Label, Localizer.T("err.throttledApply")));
                throttled = true;
                break;
            }
            catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or InvalidDataException or IOException)
            {
                _logger.SetPosterFailed(ex, card.Title, setId);
                errors.Add(new ApplyError(member.Label, ex.Message));
                if (s.LoggedInAs is null)
                {
                    break;   // Sitzung abgelaufen
                }
            }
            catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
            {
                // Zeitüberschreitung einer Anfrage – kein Abbruch des Auftrags.
                _logger.SetPosterFailed(ex, card.Title, setId);
                errors.Add(new ApplyError(member.Label, Localizer.T("err.timeout")));
            }
        }

        if (ok > 0 && titleId is not null)
        {
            await AdoptSameAsync(g, map, wanted, uploader, $"{set.Title} – {uploader}", "tpdb:" + setId, ct).ConfigureAwait(false);
        }

        _logger.SetApplied(ok, set.Title, uploader, g.Item.Name, errors.Count);

        // Hat das Set noch andere Titel (z. B. weitere Filme einer Reihe), lohnt sich das Merken für neue Titel daraus.
        var mapped = map.Values.Select(c => c.PosterId).ToHashSet(StringComparer.Ordinal);
        var others = set.Posters.Any(c => !mapped.Contains(c.PosterId) && SetMapper.IsTitleCard(c));
        return new ApplyOutcome(ok, errors, throttled, others);
    }

    // Poster, die schon genau dieses Bild zeigen, werden nicht noch einmal geladen. Ohne gemerkte Herkunft (z. B. poster.jpg im
    // Medienordner) stünden sie weiter als „Standard“ da, obwohl sie zum Set gehören: Herkunft nachtragen, Bild unverändert.
    private async Task AdoptSameAsync(PosterGroup g, Dictionary<Guid, TpdbCard> map, HashSet<string> applied, string? uploader, string packName, string packId, CancellationToken ct)
    {
        foreach (var (memberId, card) in map.Where(kv => !applied.Contains(kv.Value.PosterId) && kv.Value.Preview is not null))
        {
            var item = g.Members.First(m => m.Item.Id.Equals(memberId)).Item;
            if (_svc.CurrentRecord(item) is not null)
            {
                continue;
            }

            var preview = await _tpdb.PreviewAsync(card.Preview!, ct).ConfigureAwait(false);
            if (preview is not null && PosterService.LooksSame(item, "tpdb:" + card.PosterId, () => preview))
            {
                _svc.Remember(item, uploader, packName, packId, card.Title);
            }
        }
    }
}
