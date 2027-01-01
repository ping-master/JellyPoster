using System.Globalization;
using System.Net;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Hält Serien und Sammlungen einheitlich: Fehlt einer Serie das Poster einer (neuen) Staffel oder einer Sammlung das eines Films,
/// kommt es vom selben Ersteller, aus dem die übrigen Poster stammen – einzeln von ThePosterDB (Staffel-Filter der Titelseite,
/// auch einzeln hochgeladene Poster; über die Server-Anmeldung; je Serie/Sammlung höchstens wöchentlich bzw. bei alten Lücken
/// monatlich nachgesehen). Zählt ThePosterDB die Staffeln anders als die Bibliothek, nur mit gespeicherter Staffel-Zuordnung.
/// Läuft täglich um 05:30 und 20 Minuten nach neuen Elementen in der Bibliothek (SeasonWatcher).
/// </summary>
public class NewSeasonsTask : IScheduledTask
{
    private readonly PosterService _svc;
    private readonly Origins _origins;
    private readonly IgnoreList _ignore;
    private readonly TpdbClient _tpdb;
    private readonly TitleChoices _choices;
    private readonly SeasonMaps _maps;
    private readonly SetLibrary _sets;
    private readonly ILogger<NewSeasonsTask> _logger;

    /// <summary>
    /// Initialisiert eine neue Instanz der <see cref="NewSeasonsTask"/> Klasse.
    /// </summary>
    /// <param name="svc">Der Poster-Dienst.</param>
    /// <param name="origins">Die Herkunft der Poster.</param>
    /// <param name="ignore">Die ausgeblendeten Elemente.</param>
    /// <param name="tpdb">Der ThePosterDB-Zugang.</param>
    /// <param name="choices">Die von Hand gewählten Titel.</param>
    /// <param name="maps">Die gespeicherten Staffel-Zuordnungen.</param>
    /// <param name="sets">Die Set-Bibliothek (gemerkte Sets).</param>
    /// <param name="config">Die Servereinstellungen (Anzeigesprache für Texte ohne Anfrage).</param>
    /// <param name="logger">Der Logger.</param>
    public NewSeasonsTask(PosterService svc, Origins origins, IgnoreList ignore, TpdbClient tpdb, TitleChoices choices, SeasonMaps maps, SetLibrary sets, IServerConfigurationManager config, ILogger<NewSeasonsTask> logger)
    {
        ArgumentNullException.ThrowIfNull(config);
        Localizer.ServerLanguage = () => config.Configuration.UICulture;
        _sets = sets;
        _svc = svc;
        _origins = origins;
        _ignore = ignore;
        _tpdb = tpdb;
        _choices = choices;
        _maps = maps;
        _logger = logger;
    }

    /// <inheritdoc />
    public string Name => Localizer.T("task.name");

    /// <inheritdoc />
    public string Key => "JellyPosterNewSeasons";

    /// <inheritdoc />
    public string Description => Localizer.T("task.description");

    /// <inheritdoc />
    public string Category => "JellyPoster";

    private static string LookupFile => Path.Combine(AppliedState.DataDir, "tpdb-nachsehen.json");

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() =>
        [new TaskTriggerInfo { Type = TaskTriggerInfoType.DailyTrigger, TimeOfDayTicks = TimeSpan.FromHours(5.5).Ticks }];

    /// <inheritdoc />
    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(progress);
        var cfg = JellyPosterPlugin.Instance?.Configuration;
        if (cfg?.AutoNewSeasons == false)
        {
            _logger.AutoDisabled();
            return;
        }

        var fillGaps = cfg?.AutoFillGaps != false;
        _svc.Matcher.Invalidate();
        var groups = _origins.Compute(movies: false);
        progress.Report(10);

        // Was fehlt wo? Nur Gruppen mit einem Ersteller; neue Elemente immer, alte Lücken nur mit „Lücken schließen“.
        var work = new List<(PosterGroup G, List<PosterMember> Need, bool Fresh)>();
        foreach (var g in groups)
        {
            if (g.Origin is null || _ignore.Contains(g.Item.Id))
            {
                continue;
            }

            // Nachträglich ersetzte Poster sind gewollt anders – nicht überschreiben.
            var need = g.Members.Where(m => !m.Covered && !m.Replaced && (fillGaps || m.Item.DateCreated > g.Since)).ToList();
            if (need.Count > 0)
            {
                work.Add((g, need, need.Any(m => m.Item.DateCreated > g.Since)));
            }
        }

        var applied = 0;
        progress.Report(20);

        // Von ThePosterDB: je fehlendem Element das Poster desselben Erstellers.
        var open = work;
        var session = _tpdb.Session;
        if (open.Count > 0 && session.LoggedInAs is null)
        {
            _logger.GapsButNotLoggedIn(open.Count);
        }
        else if (open.Count > 0)
        {
            var lookups = LoadLookups();
            var done = 0;
            foreach (var (g, need, fresh) in open)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress.Report(20 + (80.0 * done++ / open.Count));
                var wait = fresh ? TimeSpan.FromDays(7) : TimeSpan.FromDays(30);
                var had = lookups.TryGetValue(g.Item.Id, out var last);
                if (had && DateTime.UtcNow - last < wait)
                {
                    continue;
                }

                // Vor dem Nachsehen vermerken: Titel, die dauerhaft scheitern, sollen ThePosterDB nicht bei jedem Lauf belasten.
                lookups[g.Item.Id] = DateTime.UtcNow;
                SaveLookups(lookups);
                try
                {
                    applied += await FromTpdb(session, g, need, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException)
                {
                    _logger.GapLookupFailed(ex, g.Item.Name);
                    if (session.LoggedInAs is null || IsUnavailable(ex))
                    {
                        // Sitzung abgelaufen bzw. ThePosterDB gerade nicht verfügbar (bremst, Störung, nicht erreichbar): nicht als
                        // nachgesehen zählen und aufhören – der nächste Lauf versucht diese und die folgenden Titel wieder.
                        if (had)
                        {
                            lookups[g.Item.Id] = last;
                        }
                        else
                        {
                            lookups.Remove(g.Item.Id);
                        }

                        SaveLookups(lookups);
                        break;
                    }
                }
            }
        }

        // Gemerkte Sets: neue Titel, für die ein gemerktes Set Poster hat (z. B. ein neuer Stephen-King-Film).
        if (_sets.Remembered.All().Count > 0)
        {
            if (session.LoggedInAs is null)
            {
                _logger.RememberedNotChecked();
            }
            else
            {
                try
                {
                    applied += await _sets.AutoAsync(session, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException)
                {
                    _logger.RememberedCheckFailed(ex);
                }
            }
        }

        progress.Report(100);
        _logger.MissingApplied(applied);
    }

    private static void SaveLookups(Dictionary<Guid, DateTime> d) => StateFile.Save(LookupFile, d);

    // Fehler, die nicht am Titel liegen: keine Antwort, 429, 403 (Cloudflare) oder 5xx. Ein 404 o. Ä. gehört zum Titel.
    private static bool IsUnavailable(Exception ex) =>
        ex is HttpRequestException { StatusCode: null or HttpStatusCode.TooManyRequests or HttpStatusCode.Forbidden or >= HttpStatusCode.InternalServerError };

    private Dictionary<Guid, DateTime> LoadLookups() => StateFile.Load<Dictionary<Guid, DateTime>>(LookupFile, _logger) ?? [];

    // Je fehlendem Element die passende ThePosterDB-Seite öffnen (Staffel per Filter „?season=N“ – bei abweichender Zählung
    // über die gespeicherte Zuordnung –, Serien-/Sammlungsposter auf der Titelseite, Filme auf ihrer eigenen Seite), dort das
    // Poster desselben Erstellers nehmen – egal ob es in einem Set steckt oder einzeln hochgeladen wurde – und genau dieses
    // Poster laden und auf das Element setzen.
    private async Task<int> FromTpdb(TpdbSession session, PosterGroup g, List<PosterMember> need, CancellationToken ct)
    {
        var applied = 0;
        string? groupTitle = null;
        SeasonCheck? check = null;
        var groupSearched = false;
        foreach (var m in need.ToList())
        {
            ct.ThrowIfCancellationRequested();
            string? titleId;
            string? season = null;
            if (m.Item is Season || m.Item.Id.Equals(g.Item.Id))
            {
                if (!groupSearched)
                {
                    groupSearched = true;
                    groupTitle = (await TpdbFinder.ResolveAsync(session, g.Item, ct, _choices.Get(g.Item.Id)).ConfigureAwait(false)).Chosen?.Id;
                    if (groupTitle is not null)
                    {
                        check = SeasonCheck.For(g, await session.TitlePageAsync(groupTitle, 1, null, ct).ConfigureAwait(false), groupTitle, _maps);
                    }
                }

                titleId = groupTitle;
                if (m.Item is Season se)
                {
                    if (se.IndexNumber is not int n || check?.ToTpdb(n) is not int t)
                    {
                        _logger.SeasonSkippedMismatch(g.Item.Name, m.Label);
                        continue;
                    }

                    season = t.ToString(CultureInfo.InvariantCulture);
                }
            }
            else
            {
                // Film einer Sammlung bzw. Serie einer Serien-Sammlung: eigene Titelseite.
                titleId = (await TpdbFinder.ResolveAsync(session, m.Item, ct, _choices.Get(m.Item.Id)).ConfigureAwait(false)).Chosen?.Id;
            }

            if (titleId is null)
            {
                continue;
            }

            // Karte des Erstellers auf den ersten Seiten suchen.
            TpdbCard? card = null;
            string? pageUrl = null;
            for (var page = 1; page <= 3 && card is null; page++)
            {
                var tp = await session.TitlePageAsync(titleId, page, season, ct).ConfigureAwait(false);
                card = tp.Cards.FirstOrDefault(c => string.Equals(c.Uploader, g.Origin, StringComparison.OrdinalIgnoreCase));
                pageUrl = TpdbSession.TitleUrl(titleId, page, season);
                if (!tp.More)
                {
                    break;
                }
            }

            if (card is null || pageUrl is null)
            {
                continue;
            }

            try
            {
                var (data, c) = await session.DownloadPosterAsync(pageUrl, card.PosterId, ct).ConfigureAwait(false);
                var setTitle = c.SetId is null ? null : TpdbClient.CachedSet(c.SetId)?.Title;
                await _svc.ApplyBytesAsync(
                    m.Item,
                    data,
                    c.Uploader,
                    $"{setTitle ?? "ThePosterDB"} – {c.Uploader}",
                    c.SetId is null ? "tpdb-poster:" + c.PosterId : "tpdb:" + c.SetId,
                    c.Title,
                    ct).ConfigureAwait(false);
                m.Covered = true;
                applied++;
                _logger.GapPosterApplied(g.Item.Name, m.Label, c.Title, c.Uploader);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                _logger.GapPosterFailed(ex, g.Item.Name, m.Label);
            }
        }

        return applied;
    }
}
