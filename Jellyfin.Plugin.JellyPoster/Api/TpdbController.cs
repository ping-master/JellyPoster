using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellyPoster.Api;

/// <summary>
/// ThePosterDB im Kontext der eigenen Bibliothek: zu einem Element die Sets nach Likes, mit Prüfung, ob sie alles abdecken,
/// was wir haben; Sets ansehen und anwenden, Einzelposter, Herz – alles über die eine Server-Anmeldung.
/// </summary>
[ApiController]
[Route("JellyPoster/Tpdb")]
[Authorize(Policy = "RequiresElevation")]
[Language]
public class TpdbController : ControllerBase
{
    private static readonly char[] CreatorSeparators = [',', ';', '\n'];

    private readonly TpdbClient _tpdb;
    private readonly PosterService _svc;
    private readonly Origins _origins;
    private readonly SeasonMaps _maps;
    private readonly TitleChoices _choices;
    private readonly SetLibrary _sets;
    private readonly PosterApplier _applier;
    private readonly ApplyJobs _jobs;
    private readonly ILibraryManager _libraryManager;
    private readonly ILogger<TpdbController> _logger;
    private readonly CancellationToken _stopping;

    /// <summary>
    /// Initialisiert eine neue Instanz der <see cref="TpdbController"/> Klasse.
    /// </summary>
    /// <param name="tpdb">Der ThePosterDB-Zugang.</param>
    /// <param name="svc">Der Poster-Dienst.</param>
    /// <param name="origins">Die Herkunft der Poster.</param>
    /// <param name="maps">Die gespeicherten Staffel-Zuordnungen.</param>
    /// <param name="choices">Die von Hand gewählten Titel.</param>
    /// <param name="sets">Die Set-Bibliothek (Titel eines Sets in der ganzen Bibliothek).</param>
    /// <param name="applier">Der Poster-Setzer.</param>
    /// <param name="jobs">Die Hintergrundaufträge.</param>
    /// <param name="libraryManager">Die Bibliotheksverwaltung.</param>
    /// <param name="lifetime">Die Server-Laufzeit (Setzen endet nur mit dem Server, nicht mit der Anfrage).</param>
    /// <param name="logger">Der Logger.</param>
    public TpdbController(
        TpdbClient tpdb,
        PosterService svc,
        Origins origins,
        SeasonMaps maps,
        TitleChoices choices,
        SetLibrary sets,
        PosterApplier applier,
        ApplyJobs jobs,
        ILibraryManager libraryManager,
        IHostApplicationLifetime lifetime,
        ILogger<TpdbController> logger)
    {
        ArgumentNullException.ThrowIfNull(lifetime);
        _sets = sets;
        _applier = applier;
        _jobs = jobs;
        _stopping = lifetime.ApplicationStopping;
        _tpdb = tpdb;
        _svc = svc;
        _origins = origins;
        _maps = maps;
        _choices = choices;
        _libraryManager = libraryManager;
        _logger = logger;
    }

    private TpdbSession Session => _tpdb.Session;

    /// <summary>
    /// Holt den Anmeldestand der Server-Sitzung.
    /// </summary>
    /// <returns>Konto (oder <c>null</c>) und ob die ID-Suche verfügbar ist.</returns>
    [HttpGet("Status")]
    public ActionResult Status() => Json(new { account = Session.LoggedInAs, idSearch = Session.IdSearch });

    /// <summary>
    /// Meldet den Server bei ThePosterDB an (ersetzt eine bestehende Server-Anmeldung); das Passwort wird nicht gespeichert.
    /// </summary>
    /// <param name="req">Die Anmeldedaten.</param>
    /// <param name="ct">Das Abbruch-Token.</param>
    /// <returns>Das angemeldete Konto oder eine Fehlermeldung.</returns>
    [HttpPost("Login")]
    public async Task<ActionResult> Login([FromBody] TpdbLoginRequest req, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(req);
        if (string.IsNullOrWhiteSpace(req.Login) || string.IsNullOrEmpty(req.Password))
        {
            return Fail(Localizer.T("err.loginMissing"));
        }

        _tpdb.Logout();   // frische Sitzung, ersetzt eine bestehende Server-Anmeldung
        return await Guard(async () =>
        {
            var ok = await Session.LoginAsync(req.Login, req.Password, ct).ConfigureAwait(false);
            return ok ? Json(new { account = Session.LoggedInAs }) : Fail(Localizer.T("err.loginFailed"), 401);
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// Meldet den Server bei ThePosterDB ab.
    /// </summary>
    /// <returns>204.</returns>
    [HttpDelete("Login")]
    public ActionResult Logout()
    {
        _tpdb.Logout();
        return NoContent();
    }

    /// <summary>
    /// Freie Suche (wenn der Titel nicht automatisch gefunden wurde).
    /// </summary>
    /// <param name="term">Der Suchbegriff.</param>
    /// <param name="section">Der Bereich: „shows“, „movies“ oder „collections“.</param>
    /// <param name="ct">Das Abbruch-Token.</param>
    /// <returns>Höchstens 30 Treffer.</returns>
    [HttpGet("Search")]
    public Task<ActionResult> Search([FromQuery] string term, [FromQuery] string section = "shows", CancellationToken ct = default) => Guard(async () =>
    {
        if (string.IsNullOrWhiteSpace(term))
        {
            return Json(Array.Empty<object>());
        }

        var hits = await Session.SearchAsync(term.Trim(), section, ct).ConfigureAwait(false);
        return Json(hits.Take(30).Select(h => new { id = h.Id, name = h.Name, year = h.Year }));
    });

    /// <summary>
    /// Sets zu einem Element, nach Likes sortiert (Titelseite mit „sort=Likes“, Seite 1–2). Je Set: deckt es alles ab, was wir
    /// haben (state „complete“), nur einen Teil („partial“) oder ist das noch zu prüfen („pending“ → Coverage/{setId})?
    /// Sets mit weniger Postern als nötig gelten ohne Abruf als unvollständig.
    /// </summary>
    /// <param name="itemId">Die Element-ID.</param>
    /// <param name="titleId">Die ThePosterDB-Titel-ID; ohne = automatisch gefunden.</param>
    /// <param name="ct">Das Abbruch-Token.</param>
    /// <returns>Titel, Kandidaten, Staffel-Zählung und Sets.</returns>
    [HttpGet("Sets/{itemId}")]
    public Task<ActionResult> Sets([FromRoute] Guid itemId, [FromQuery] string? titleId = null, CancellationToken ct = default) => Guard(async () =>
    {
        var g = Group(itemId);
        if (g is null || (titleId is not null && !TpdbClient.IsId(titleId)))
        {
            return BadRequest();
        }

        var s = Session;
        var (hits, chosen, via, _) = await TpdbFinder.ResolveAsync(s, g.Item, ct, _choices.Get(g.Item.Id)).ConfigureAwait(false);
        var tid = titleId ?? chosen?.Id;
        var needed = SetMapper.Needed(g);
        var head = new
        {
            item = new { id = g.Item.Id, name = g.Item.Name, year = g.Item.ProductionYear, kind = g.Kind },
            via = titleId is not null && titleId != chosen?.Id ? "Auswahl" : chosen is null ? null : via,
            candidates = hits.Take(12).Select(h => new { id = h.Id, name = h.Name, year = h.Year }),
            section = TpdbFinder.Section(g.Item),
            account = s.LoggedInAs,
            needed = needed.Count,
        };
        if (tid is null)
        {
            return Json(new { head.item, head.via, head.candidates, head.section, head.account, head.needed, titleId = (string?)null, sets = Array.Empty<object>() });
        }

        var p1 = await s.TitlePageAsync(tid, 1, null, ct, "Likes").ConfigureAwait(false);
        var cards = p1.Cards.ToList();
        var more = p1.More;
        if (more)
        {
            var p2 = await s.TitlePageAsync(tid, 2, null, ct, "Likes").ConfigureAwait(false);
            cards.AddRange(p2.Cards.Where(c => cards.All(x => x.PosterId != c.PosterId)));
            more = p2.More;
        }

        // Sammlung ohne eigene Poster auf ThePosterDB (der Sammlungseintrag ist leer, die Sets hängen dort nur an den Filmen):
        // Sets von der Titelseite des ersten Films, sofern sie mehr als ein Poster haben; zugeordnet wird wie sonst über die Dateinamen.
        if (cards.Count == 0 && g.Item is BoxSet
            && g.Members.Select(m => m.Item).OfType<Movie>().OrderBy(m => m.ProductionYear ?? 9999).FirstOrDefault() is Movie firstMovie)
        {
            var (_, fc, _, _) = await TpdbFinder.ResolveAsync(s, firstMovie, ct, _choices.Get(firstMovie.Id)).ConfigureAwait(false);
            if (fc is not null)
            {
                var fp = await s.TitlePageAsync(fc.Id, 1, null, ct, "Likes").ConfigureAwait(false);
                cards.AddRange(fp.Cards.Where(c => c.SetId is not null && c.SetCount > 1).DistinctBy(c => c.SetId));
            }
        }

        // Bevorzugte Sprache: eine gefilterte Titelseite dazu (nur, wenn ThePosterDB die Sprache für diesen Titel anbietet);
        // ihre Poster werden markiert, fehlende Sets kommen hinten dazu – sortiert wird in der Oberfläche
        var lang = PreferredLanguage(p1);
        var inLang = new HashSet<string>(StringComparer.Ordinal);
        if (lang is not null)
        {
            var lp = await s.TitlePageAsync(tid, 1, null, ct, "Likes", lang).ConfigureAwait(false);
            inLang.UnionWith(lp.Cards.Select(c => c.PosterId));
            cards.AddRange(lp.Cards.Where(c => cards.All(x => x.PosterId != c.PosterId)));
        }

        var check = SeasonCheck.For(g, p1, tid, _maps);

        // Nur ein Element nötig, und das ist der Titel selbst (Film, Serie ohne Staffeln): jedes Poster der Titelseite passt
        var trivial = needed.Count <= 1 && needed.All(m => m.Item.Id.Equals(g.Item.Id));
        var preferred = PreferredCreators();
        var current = await CurrentSetsAsync(g, cards, ct).ConfigureAwait(false);
        var sets = cards.Select((c, i) =>
        {
            string state;
            object? coverage = null;
            if (trivial)
            {
                state = "complete";
                coverage = new { covered = 1, needed = 1, missing = Array.Empty<string>() };
            }
            else if (c.SetId is null)
            {
                state = "single";
            }
            else if (TpdbClient.CachedSet(c.SetId) is TpdbSet cached)
            {
                var cv = SetMapper.Coverage(SetMapper.Map(cached.Posters, g, p1.Name, p1.Year, _svc.Matcher, check), g);
                state = cv.Complete ? "complete" : "partial";
                coverage = new { covered = cv.Covered, needed = cv.Needed, missing = cv.Missing };
            }
            else
            {
                state = c.SetCount < needed.Count ? "partial" : "pending";
            }

            return new
            {
                posterId = c.PosterId,
                setId = c.SetId,
                title = c.Title,
                uploader = c.Uploader,
                count = c.SetCount,
                preview = c.Preview,
                liked = c.Liked,
                canLike = c.Liked is not null,
                page = c.Page,
                lang = c.Language,
                inLang = inLang.Contains(c.PosterId),
                rank = i,
                preferred = c.Uploader is not null && preferred.Contains(c.Uploader),

                // „wie bisher“: die jetzigen Poster stammen aus genau diesem Set; „gleicher Ersteller“: anderes Set desselben Erstellers
                origin = current.Contains(c.PosterId),
                sameCreator = g.Origin is not null && string.Equals(c.Uploader, g.Origin, StringComparison.OrdinalIgnoreCase),
                state,
                coverage,
            };
        }).ToList();

        return Json(new
        {
            head.item,
            head.via,
            head.candidates,
            head.section,
            head.account,
            head.needed,
            trivial,
            titleId = tid,
            title = new { id = tid, name = p1.Name, year = p1.Year, url = TpdbSession.TitleUrl(tid, 1, null, "Likes") },
            seasons = SeasonJson(g, check),
            more,
            language = lang,
            sets,
        });
    });

    /// <summary>
    /// Prüft, ob ein Set alles abdeckt (Aufbau 7 Tage im Cache) – für die schrittweise Prüfung in der Oberfläche.
    /// </summary>
    /// <param name="setId">Die Set-ID.</param>
    /// <param name="itemId">Die Element-ID.</param>
    /// <param name="titleId">Die ThePosterDB-Titel-ID.</param>
    /// <param name="ct">Das Abbruch-Token.</param>
    /// <returns>Zustand und Abdeckung.</returns>
    [HttpGet("Coverage/{setId}")]
    public Task<ActionResult> Coverage([FromRoute] string setId, [FromQuery] Guid itemId, [FromQuery] string titleId, CancellationToken ct = default) => Guard(async () =>
    {
        var g = Group(itemId);
        if (g is null || !TpdbClient.IsId(setId) || !TpdbClient.IsId(titleId))
        {
            return BadRequest();
        }

        var p1 = await Session.TitlePageAsync(titleId, 1, null, ct, "Likes").ConfigureAwait(false);
        var set = await _tpdb.SetStructureAsync(setId, ct).ConfigureAwait(false);
        var cv = SetMapper.Coverage(SetMapper.Map(set.Posters, g, p1.Name, p1.Year, _svc.Matcher, SeasonCheck.For(g, p1, titleId, _maps)), g);
        return Json(new { setId, state = cv.Complete ? "complete" : "partial", coverage = new { covered = cv.Covered, needed = cv.Needed, missing = cv.Missing } });
    });

    /// <summary>
    /// Zeigt ein Set im Kontext eines Elements: je Element der Gruppe „Jetzt“ und das passende Poster aus dem Set.
    /// </summary>
    /// <param name="setId">Die Set-ID.</param>
    /// <param name="itemId">Die Element-ID.</param>
    /// <param name="titleId">Die ThePosterDB-Titel-ID (für die Staffel-Zählung).</param>
    /// <param name="ct">Das Abbruch-Token.</param>
    /// <returns>Set mit Kacheln je Element.</returns>
    [HttpGet("Set/{setId}")]
    public Task<ActionResult> Set([FromRoute] string setId, [FromQuery] Guid itemId, [FromQuery] string? titleId = null, CancellationToken ct = default) => Guard(async () =>
    {
        var g = Group(itemId);
        if (g is null || !TpdbClient.IsId(setId) || (titleId is not null && !TpdbClient.IsId(titleId)))
        {
            return BadRequest();
        }

        var s = Session;
        var (name, year, check) = await TitleContext(s, g, titleId, ct).ConfigureAwait(false);
        var set = await s.SetAsync(setId, false, ct).ConfigureAwait(false);
        TpdbClient.StoreSet(set);
        var map = SetMapper.Map(set.Posters, g, name, year, _svc.Matcher, check);

        // Vorschauen der passenden Poster vorab laden (öffentliches CDN, höchstens 4 gleichzeitig) – für „schon gleich“
        var previews = new Dictionary<string, byte[]?>(StringComparer.Ordinal);
        await Task.WhenAll(map.Values.Where(c => c.Preview is not null).Select(async c =>
        {
            var data = await _tpdb.PreviewAsync(c.Preview!, ct).ConfigureAwait(false);
            lock (previews)
            {
                previews[c.PosterId] = data;
            }
        })).ConfigureAwait(false);

        var tiles = g.Members.Select(m =>
        {
            map.TryGetValue(m.Item.Id, out var c);
            var rec = _svc.CurrentRecord(m.Item);
            var fromSet = c is not null && rec is not null && rec.PackId == "tpdb:" + setId && rec.File == c.Title;
            var same = fromSet || (c is not null && previews.GetValueOrDefault(c.PosterId) is byte[] pv && PosterService.LooksSame(m.Item, "tpdb:" + c.PosterId, () => pv));
            return new
            {
                memberId = m.Item.Id,
                label = m.Label,
                specials = m.Specials,
                tag = _svc.CurrentTag(m.Item),
                hasBackup = PosterService.BackupFile(m.Item.Id) is not null,
                covered = m.Covered,
                replaced = m.Replaced,
                creator = m.Creator,
                same,
                poster = c is null ? null : new { posterId = c.PosterId, preview = c.Preview, title = c.Title, page = c.Page, liked = c.Liked, canLike = c.Liked is not null },
            };
        }).ToList();
        ImageTools.SaveSignatures();

        var cv = SetMapper.Coverage(map, g);
        return Json(new
        {
            id = set.Id,
            title = set.Title,
            uploader = set.Uploader,
            url = TpdbSession.SetUrl(setId),
            account = s.LoggedInAs,
            total = set.Posters.Count,
            others = set.Posters.Count - map.Count,
            coverage = new { covered = cv.Covered, needed = cv.Needed, missing = cv.Missing, complete = cv.Complete },
            seasonsUncertain = !check.Usable,
            tiles,
        });
    });

    /// <summary>
    /// Liefert ein öffentliches Vorschaubild von ThePosterDB (zwischengespeichert). Ohne Anmeldung erreichbar, weil der Browser sie in
    /// &lt;img&gt; lädt; von ThePosterDB geholt wird deshalb nur, was das Plugin selbst ausgegeben hat (siehe <see cref="TpdbClient.PublicPreviewAsync"/>).
    /// </summary>
    /// <param name="u">Die Adresse des Vorschaubilds.</param>
    /// <param name="ct">Das Abbruch-Token.</param>
    /// <returns>Das Bild oder 404.</returns>
    [HttpGet("Img")]
    [AllowAnonymous]
    public Task<ActionResult> Img([FromQuery] string u, CancellationToken ct) => Guard(async () =>
    {
        var data = string.IsNullOrEmpty(u) ? null : await _tpdb.PublicPreviewAsync(u, ct).ConfigureAwait(false);
        if (data is null)
        {
            return NotFound();
        }

        Response.Headers.CacheControl = "public, max-age=2592000";
        return File(data, "image/jpeg");
    });

    /// <summary>
    /// Lädt ausgewählte Poster eines Sets (je Poster wie der Klick auf „Download“) und setzt sie auf ihre Elemente – auch wenn
    /// der Browser die Anfrage abbricht.
    /// </summary>
    /// <param name="req">Set, Element, Titel und Poster.</param>
    /// <returns>Zahl der gesetzten Poster und Fehler.</returns>
    [HttpPost("Apply")]
    public Task<ActionResult> Apply([FromBody] TpdbApplyRequest req) => Guard(async () =>
    {
        ArgumentNullException.ThrowIfNull(req);
        var g = Group(req.ItemId);
        if (g is null || !TpdbClient.IsId(req.SetId) || (req.TitleId is not null && !TpdbClient.IsId(req.TitleId)) || !req.PosterIds.All(TpdbClient.IsId))
        {
            return BadRequest();
        }

        if (Session.LoggedInAs is null)
        {
            return Fail(Localizer.T("err.loginToDownload"), 401);
        }

        // Nicht an die Anfrage gebunden: Verlässt man die Seite, werden die Poster trotzdem fertig gesetzt.
        var r = await _applier.ApplySetAsync(req.ItemId, req.SetId, req.TitleId, req.PosterIds, _stopping).ConfigureAwait(false);

        // Wie beim Auftrag mit weiteren Titeln: Set merken, damit später hinzukommende Titel daraus es automatisch bekommen.
        var remembered = false;
        if (req.Remember && r.Ok > 0 && r.OtherTitles)
        {
            try
            {
                remembered = await _jobs.RememberAsync(req.SetId).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or IOException)
            {
                _logger.RememberedSetUnavailable(req.SetId, ex.Message);
            }
        }

        return Json(new { ok = r.Ok, errors = r.Errors.Select(e => new { label = e.Label, message = e.Message }), remembered });
    });

    /// <summary>
    /// Einzelne Poster für ein Element, nach Likes: Serien-, Film- oder Sammlungsposter von dessen Titelseite, Staffeln über den
    /// Staffel-Filter der Serien-Titelseite (auch einzeln hochgeladene Poster, nicht nur Sets).
    /// </summary>
    /// <param name="itemId">Die Element-ID.</param>
    /// <param name="titleId">Die ThePosterDB-Titel-ID; ohne = automatisch gefunden.</param>
    /// <param name="page">Die Seitennummer.</param>
    /// <param name="season">Der Staffel-Filter; ohne = aus der Staffel des Elements.</param>
    /// <param name="ct">Das Abbruch-Token.</param>
    /// <returns>Poster der Seite.</returns>
    [HttpGet("Singles")]
    public Task<ActionResult> Singles([FromQuery] Guid itemId, [FromQuery] string? titleId = null, [FromQuery] int page = 1, [FromQuery] string? season = null, CancellationToken ct = default) => Guard(async () =>
    {
        var item = _libraryManager.GetItemById(itemId);
        if (item is null || (titleId is not null && !TpdbClient.IsId(titleId)) || (season is not null && season != "n" && !TpdbClient.IsId(season)))
        {
            return BadRequest();
        }

        BaseItem titleItem = item is Season se0 && se0.Series is Series ser0 ? ser0 : item;
        if (item is Season { IndexNumber: null })
        {
            return BadRequest();
        }

        var s = Session;
        var tid = titleId ?? (await TpdbFinder.ResolveAsync(s, titleItem, ct, _choices.Get(titleItem.Id)).ConfigureAwait(false)).Chosen?.Id;
        if (tid is null)
        {
            return Json(new { itemId, titleId = (string?)null, season, page, more = false, posters = Array.Empty<object>(), account = s.LoggedInAs });
        }

        // Staffel: über die Staffel-Zählung (z. B. Staffel 3 hier = Season 5 dort), sonst wie gewählt
        var uncertain = false;
        var head = await s.TitlePageAsync(tid, 1, null, ct, "Likes").ConfigureAwait(false);
        if (season is null && item is Season se && Group(item.Id) is PosterGroup g)
        {
            var check = SeasonCheck.For(g, head, tid, _maps);
            uncertain = !check.Usable;
            season = (check.ToTpdb(se.IndexNumber!.Value) ?? se.IndexNumber!.Value).ToString(CultureInfo.InvariantCulture);
        }

        season = season == "n" ? null : season;
        page = Math.Clamp(page, 1, 50);
        var tp = await s.TitlePageAsync(tid, page, season, ct, "Likes").ConfigureAwait(false);
        var cards = tp.Cards;

        // Bevorzugte Sprache: deren Poster (gefilterte Seite 1) stehen auf Seite 1 vorn und kommen danach nicht noch einmal
        var lang = PreferredLanguage(head);
        var inLang = new HashSet<string>(StringComparer.Ordinal);
        if (lang is not null)
        {
            var lp = await s.TitlePageAsync(tid, 1, season, ct, "Likes", lang).ConfigureAwait(false);
            inLang.UnionWith(lp.Cards.Select(c => c.PosterId));
            var rest = tp.Cards.Where(c => !inLang.Contains(c.PosterId));
            cards = (page == 1 ? lp.Cards.Concat(rest) : rest).ToList();
        }

        var rec = _svc.CurrentRecord(item);
        var preferred = PreferredCreators();
        return Json(new
        {
            itemId,
            titleId = tid,
            season,
            page,
            more = tp.More,
            uncertain,
            seasons = head.Seasons.Select(kv => new { value = kv.Key, label = kv.Value }),
            url = TpdbSession.TitleUrl(tid, 1, season, "Likes"),
            account = s.LoggedInAs,
            language = lang,
            posters = cards.Select((c, i) => new
            {
                posterId = c.PosterId,
                setId = c.SetId,
                title = c.Title,
                uploader = c.Uploader,
                count = c.SetCount,
                preview = c.Preview,
                liked = c.Liked,
                canLike = c.Liked is not null,
                page = c.Page,
                lang = c.Language,
                inLang = inLang.Contains(c.PosterId),
                preferred = c.Uploader is not null && preferred.Contains(c.Uploader),
                current = rec is not null && Path.GetFileNameWithoutExtension(rec.File) == c.Title
                          && string.Equals(rec.CreatorName(), c.Uploader, StringComparison.OrdinalIgnoreCase),
            }),
        });
    });

    /// <summary>
    /// Setzt ein einzelnes Poster einer Titelseite auf ein Element – auch wenn der Browser die Anfrage abbricht.
    /// </summary>
    /// <param name="req">Titel, Staffel, Seite, Poster und Ziel.</param>
    /// <returns>Das neue Bild-Tag.</returns>
    [HttpPost("ApplySingle")]
    public Task<ActionResult> ApplySingle([FromBody] TpdbSingleRequest req) => Guard(async () =>
    {
        ArgumentNullException.ThrowIfNull(req);
        var target = _libraryManager.GetItemById(req.TargetId);
        if (target is null || !TpdbClient.IsId(req.TitleId) || !TpdbClient.IsId(req.PosterId) || (req.Season is not null && !TpdbClient.IsId(req.Season))
            || (req.Language is not null && !TpdbSession.IsLanguage(req.Language)))
        {
            return BadRequest();
        }

        var s = Session;
        if (s.LoggedInAs is null)
        {
            return Fail(Localizer.T("err.loginToDownload"), 401);
        }

        var url = TpdbSession.TitleUrl(req.TitleId, Math.Clamp(req.Page, 1, 50), req.Season, "Likes", req.Language);

        // Nicht an die Anfrage gebunden (wie Apply).
        var (data, card) = await s.DownloadPosterAsync(url, req.PosterId, _stopping).ConfigureAwait(false);
        var setTitle = card.SetId is null ? null : TpdbClient.CachedSet(card.SetId)?.Title;
        await _svc.ApplyBytesAsync(
            target,
            data,
            card.Uploader,
            $"{setTitle ?? "ThePosterDB"} – {card.Uploader}",
            card.SetId is null ? "tpdb-poster:" + card.PosterId : "tpdb:" + card.SetId,
            card.Title,
            _stopping).ConfigureAwait(false);
        _logger.SingleApplied(card.Title, card.Uploader, target.Name);
        return Json(new { ok = 1, tag = _svc.CurrentTag(target) });
    });

    /// <summary>
    /// Merkt den ThePosterDB-Titel für ein Element (<c>null</c> = wieder automatisch) – gilt auch für die Staffel-Automatik.
    /// </summary>
    /// <param name="req">Element und Titel.</param>
    /// <returns>204.</returns>
    [HttpPost("Choose")]
    public ActionResult Choose([FromBody] ChooseRequest req)
    {
        ArgumentNullException.ThrowIfNull(req);
        if (_libraryManager.GetItemById(req.ItemId) is null || (req.TitleId is not null && !TpdbClient.IsId(req.TitleId)))
        {
            return BadRequest();
        }

        _choices.Set(req.ItemId, req.TitleId);
        return NoContent();
    }

    /// <summary>
    /// Speichert die Staffel-Zuordnung einer Serie (leer = löschen).
    /// </summary>
    /// <param name="req">Serie, Titel und Zuordnung.</param>
    /// <returns>204.</returns>
    [HttpPost("SeasonMap")]
    public ActionResult SeasonMap([FromBody] SeasonMapRequest req)
    {
        ArgumentNullException.ThrowIfNull(req);
        if (_libraryManager.GetItemById(req.ItemId) is not Series || !TpdbClient.IsId(req.TitleId) || Group(req.ItemId) is not PosterGroup g)
        {
            return BadRequest();
        }

        var known = g.Members.Select(m => m.Item).OfType<Season>().Where(x => x.IndexNumber is > 0).Select(x => x.IndexNumber!.Value).ToList();
        var map = req.Map?.Where(kv => kv.Key >= 0 && kv.Value >= 0).ToDictionary(kv => kv.Key, kv => kv.Value);
        _maps.Set(req.ItemId, req.TitleId, map is { Count: > 0 } ? map : null, known);
        return NoContent();
    }

    /// <summary>
    /// Schaltet das Herz eines Posters um (wie der Klick auf ThePosterDB).
    /// </summary>
    /// <param name="req">Poster und Seite, auf der es steht.</param>
    /// <param name="ct">Das Abbruch-Token.</param>
    /// <returns>Der neue Herz-Zustand.</returns>
    [HttpPost("Like")]
    public Task<ActionResult> Like([FromBody] TpdbLikeRequest req, CancellationToken ct) => Guard(async () =>
    {
        ArgumentNullException.ThrowIfNull(req);
        if (!TpdbClient.IsId(req.PosterId) || !(TpdbClient.IsId(req.SetId) || TpdbClient.IsId(req.TitleId))
            || (req.Season is not null && !TpdbClient.IsId(req.Season)) || (req.Language is not null && !TpdbSession.IsLanguage(req.Language)))
        {
            return BadRequest();
        }

        var page = Math.Clamp(req.Page, 1, 50);
        var url = req.SetId is not null ? TpdbSession.SetUrl(req.SetId, page) : TpdbSession.TitleUrl(req.TitleId!, page, req.Season, "Likes", req.Language);
        var liked = await Session.LikeAsync(url, req.PosterId, ct).ConfigureAwait(false);
        return Json(new { liked });
    });

    /// <summary>
    /// Alle Titel der Bibliothek, für die ein Set Poster hat (ohne das geöffnete Element und seine Teile): je Titel Abdeckung,
    /// was schon gleich ist, was neu käme, und ob es vorgeschlagen wird (deckt alles ab, kein anderer Ersteller). Anwenden je
    /// Titel über POST Apply mit itemId/titleId/posterIds der Zeile.
    /// </summary>
    /// <param name="setId">Die Set-ID.</param>
    /// <param name="itemId">Das geöffnete Element (wird ausgelassen).</param>
    /// <param name="ct">Das Abbruch-Token.</param>
    /// <returns>Set und Zeilen je Titel.</returns>
    [HttpGet("SetLibrary/{setId}")]
    public Task<ActionResult> SetLibraryRows([FromRoute] string setId, [FromQuery] Guid? itemId = null, CancellationToken ct = default) => Guard(async () =>
    {
        if (!TpdbClient.IsId(setId))
        {
            return BadRequest();
        }

        HashSet<Guid>? exclude = null;
        if (itemId is Guid id && !id.Equals(Guid.Empty))
        {
            var g = Group(id);
            if (g is null)
            {
                return BadRequest();
            }

            exclude = g.Members.Select(m => m.Item.Id).Append(g.Item.Id).ToHashSet();
        }

        var set = await _tpdb.SetStructureAsync(setId, ct).ConfigureAwait(false);
        var rows = await _sets.RowsAsync(set, exclude, null, ct).ConfigureAwait(false);
        var uploader = set.Uploader ?? set.Posters.FirstOrDefault()?.Uploader;

        // Poster für Titel, die es bei uns nicht gibt – als Titel gezählt (eine Serie mit 4 Staffeln hat 5 Poster).
        var outside = set.Posters.Select(c => _svc.Matcher.Match(c.Title.Trim() + ".jpg")).Where(r => r.Group is null || r.YearMismatch).ToList();
        var outsideTitles = outside
            .Select(r => r.ParsedYear is int y ? string.Create(CultureInfo.InvariantCulture, $"{r.ParsedTitle} ({y})") : r.ParsedTitle ?? string.Empty)
            .Where(t => t.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var mem = _sets.Remembered.Get(setId);
        return Json(new
        {
            id = set.Id,
            title = set.Title,
            uploader,
            url = TpdbSession.SetUrl(setId),
            account = Session.LoggedInAs,
            total = set.Posters.Count,
            notInLibrary = outsideTitles.Count,
            notInLibraryPosters = outside.Count,
            notInLibraryTitles = outsideTitles.Take(300),
            remembered = mem is null ? null : new { since = mem.Since, autoApplied = mem.AutoApplied },
            rows = rows.Select(x =>
            {
                var main = x.Todo.FirstOrDefault() ?? x.Targets.First(m => x.Map.ContainsKey(m.Item.Id));
                return new
                {
                    itemId = x.Group.Item.Id,
                    name = x.Group.Item.Name,
                    year = x.Group.Item.ProductionYear,
                    kind = x.OnlyMain ? "Sammlung" : x.Group.Kind,
                    titleId = x.TitleId,
                    status = x.Group.Status,
                    needed = x.Needed.Count,
                    covered = x.Needed.Count - x.Missing.Count,
                    same = x.Needed.Count(m => x.Same.Contains(m.Item.Id)),
                    todo = x.Todo.Count,
                    complete = x.Complete,
                    suggested = x.Suggested(uploader),
                    ignored = x.Ignored,
                    seasonsUncertain = !x.Check.Usable && !x.SeasonsUnknown,
                    seasonsUnknown = x.SeasonsUnknown,
                    replaced = x.Targets.Count(m => m.Replaced),
                    others = x.OtherCreators(uploader),
                    missing = x.Missing.Select(m => m.Label).ToList(),
                    main = new { memberId = main.Item.Id, label = main.Label, tag = _svc.CurrentTag(main.Item), preview = x.Map[main.Item.Id].Preview },
                    posterIds = x.Todo.Select(m => x.Map[m.Item.Id].PosterId).Distinct().ToList(),
                    labels = x.Todo.Select(m => m.Label).ToList(),
                };
            }),
        });
    });

    /// <summary>
    /// Merkt ein Set (neue Titel daraus bekommen ihre Poster automatisch) oder vergisst es.
    /// </summary>
    /// <param name="req">Set und ob es gemerkt wird.</param>
    /// <param name="ct">Das Abbruch-Token.</param>
    /// <returns>Seit wann gemerkt und wie viele Poster die Automatik schon gesetzt hat.</returns>
    [HttpPost("RememberSet")]
    public Task<ActionResult> RememberSet([FromBody] RememberSetRequest req, CancellationToken ct) => Guard(async () =>
    {
        ArgumentNullException.ThrowIfNull(req);
        if (!TpdbClient.IsId(req.SetId))
        {
            return BadRequest();
        }

        if (!req.Remember)
        {
            _sets.Remembered.Set(req.SetId, null);
            _logger.SetForgotten(req.SetId);
            return NoContent();
        }

        var set = await _tpdb.SetStructureAsync(req.SetId, ct).ConfigureAwait(false);
        _sets.Remembered.Set(req.SetId, new RememberedSet { Title = set.Title, Uploader = set.Uploader, Since = DateTime.UtcNow });
        _logger.SetRemembered(set.Title, req.SetId, set.Uploader);
        var mem = _sets.Remembered.Get(req.SetId)!;
        return Json(new { since = mem.Since, autoApplied = mem.AutoApplied });
    });

    /// <summary>
    /// Listet die gemerkten Sets.
    /// </summary>
    /// <returns>Die gemerkten Sets nach Titel.</returns>
    [HttpGet("RememberedSets")]
    public ActionResult RememberedList() => Json(_sets.Remembered.All().OrderBy(kv => kv.Value.Title, StringComparer.OrdinalIgnoreCase).Select(kv => new
    {
        setId = kv.Key,
        title = kv.Value.Title,
        uploader = kv.Value.Uploader,
        since = kv.Value.Since,
        lastRun = kv.Value.LastRun,
        autoApplied = kv.Value.AutoApplied,
        url = TpdbSession.SetUrl(kv.Key),
    }));

    /// <summary>
    /// Startet einen Hintergrundauftrag: mehrere Titel nacheinander mit Postern aus Sets versorgen (Reihe, Set für die ganze
    /// Bibliothek). Läuft am Server weiter, auch wenn die Seite verlassen oder geschlossen wird.
    /// </summary>
    /// <param name="req">Art, Titel, Ansicht, ggf. zu merkendes Set und die Titel.</param>
    /// <returns>Der Stand des Auftrags.</returns>
    [HttpPost("Jobs")]
    public ActionResult StartJob([FromBody] ApplyJobRequest req)
    {
        ArgumentNullException.ThrowIfNull(req);
        var kind = req.Kind is "reihe" or "set" ? req.Kind : null;
        var title = req.Title.Trim();
        if (kind is null || title.Length is 0 or > 200 || req.Context?.Length > 200 || req.Steps.Count is 0 or > 1000
            || (req.RememberSetId is not null && !TpdbClient.IsId(req.RememberSetId)))
        {
            return BadRequest();
        }

        var steps = new List<ApplyJobStep>();
        foreach (var x in req.Steps)
        {
            if (!TpdbClient.IsId(x.SetId) || (x.TitleId is not null && !TpdbClient.IsId(x.TitleId)) || x.PosterIds.Count is 0 or > 500
                || !x.PosterIds.All(TpdbClient.IsId) || _libraryManager.GetItemById(x.ItemId) is null)
            {
                return BadRequest();
            }

            var label = x.Label.Trim();
            steps.Add(new ApplyJobStep(x.ItemId, x.SetId, x.TitleId, x.PosterIds.ToList(), label.Length is > 0 and <= 200 ? label : Localizer.T("label.title")));
        }

        if (Session.LoggedInAs is null)
        {
            return Fail(Localizer.T("err.loginToDownload"), 401);
        }

        return Json(_jobs.Start(kind, title, req.Context, req.RememberSetId, steps).Snapshot());
    }

    /// <summary>
    /// Listet die laufenden und die in den letzten 30 Minuten beendeten Hintergrundaufträge.
    /// </summary>
    /// <returns>Die Aufträge, neueste zuerst.</returns>
    [HttpGet("Jobs")]
    public ActionResult Jobs() => Json(_jobs.Recent().Select(j => j.Snapshot()));

    /// <summary>
    /// Reihe einer Sammlung: Ersteller, die für mehrere Teile Sets haben (aus den Titelseiten aller Teile), mit Reichweite und
    /// bestem Platz nach Likes. Wie viel ein Ersteller genau abdeckt, liefert ReiheCoverage (schrittweise, wegen der Set-Abrufe).
    /// </summary>
    /// <param name="itemId">Die ID der Sammlung.</param>
    /// <param name="ct">Das Abbruch-Token.</param>
    /// <returns>Teile und Ersteller.</returns>
    [HttpGet("Reihe/{itemId}")]
    public Task<ActionResult> Reihe([FromRoute] Guid itemId, CancellationToken ct = default) => Guard(async () =>
    {
        var parts = await ReihePartsAsync(itemId, ct).ConfigureAwait(false);
        if (parts is null)
        {
            return BadRequest();
        }

        var preferred = PreferredCreators();
        var withTitle = parts.Count(p => p.TitleId is not null);
        var targets = parts.SelectMany(p => p.Targets).ToList();
        var now = targets.Where(m => m.Creator is not null).GroupBy(m => m.Creator!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(x => x.Key, x => x.Count(), StringComparer.OrdinalIgnoreCase);
        var top = now.OrderByDescending(kv => kv.Value).Select(kv => kv.Key).FirstOrDefault();
        var creators = parts.SelectMany((p, pi) => p.Cards.Select((c, ci) => (Part: pi, Card: c, Rank: ci)))
            .Where(x => x.Card.Uploader is not null && x.Card.SetId is not null)
            .GroupBy(x => x.Card.Uploader!, StringComparer.OrdinalIgnoreCase)
            .Select(x => new
            {
                Uploader = x.First().Card.Uploader!,
                Reach = x.Select(y => y.Part).Distinct().Count(),
                Best = x.Min(y => y.Rank),
                Sets = x.Select(y => y.Card.SetId!).Distinct().Count(),
                Cover = x.OrderBy(y => parts[y.Part].OnlyMain ? 1 : 0).ThenBy(y => y.Part).ThenBy(y => y.Rank).First().Card,
            })
            .Where(x => x.Reach >= Math.Min(2, Math.Max(1, withTitle)))
            .OrderByDescending(x => x.Reach).ThenBy(x => x.Best)
            .Take(12)
            .ToList();

        return Json(new
        {
            account = Session.LoggedInAs,
            name = parts[0].Group.Item.Name,
            parts = parts.Select(p => new
            {
                itemId = p.Group.Item.Id,
                name = p.Name,
                kind = p.OnlyMain ? "Sammlung" : p.Group.Kind,
                titleId = p.TitleId,
                titleName = p.TpdbName,
                needed = p.Targets.Count(m => !m.Specials),
                uncertain = !p.Check.Usable,
            }),
            needed = targets.Count(m => !m.Specials),
            creators = creators.Select(c => new
            {
                uploader = c.Uploader,
                reach = c.Reach,
                best = c.Best,
                sets = c.Sets,
                preview = c.Cover.Preview,
                now = now.GetValueOrDefault(c.Uploader),
                origin = top is not null && string.Equals(top, c.Uploader, StringComparison.OrdinalIgnoreCase),
                preferred = preferred.Contains(c.Uploader),
            }),
        });
    });

    /// <summary>
    /// Was ein Ersteller für die ganze Reihe abdeckt: alle seine Sets aus den Titelseiten der Teile (Aufbau 7 Tage im Cache),
    /// je Teil das Set mit den meisten Treffern zuerst, Lücken aus seinen anderen Sets. Dazu der Plan zum Anwenden
    /// (je Teil und Set die Poster-IDs für POST Apply) – ohne Poster, die schon gleich sind.
    /// </summary>
    /// <param name="itemId">Die ID der Sammlung.</param>
    /// <param name="uploader">Der Ersteller.</param>
    /// <param name="ct">Das Abbruch-Token.</param>
    /// <returns>Abdeckung, Änderungen und Plan.</returns>
    [HttpGet("ReiheCoverage/{itemId}")]
    public Task<ActionResult> ReiheCoverage([FromRoute] Guid itemId, [FromQuery] string uploader, CancellationToken ct = default) => Guard(async () =>
    {
        if (string.IsNullOrWhiteSpace(uploader))
        {
            return BadRequest();
        }

        var parts = await ReihePartsAsync(itemId, ct).ConfigureAwait(false);
        if (parts is null)
        {
            return BadRequest();
        }

        var setIds = parts.SelectMany(p => p.Cards)
            .Where(c => c.SetId is not null && string.Equals(c.Uploader, uploader, StringComparison.OrdinalIgnoreCase))
            .Select(c => c.SetId!).Distinct().ToList();
        var sets = new List<TpdbSet>();
        foreach (var id in setIds.Take(20))
        {
            sets.Add(await _tpdb.SetStructureAsync(id, ct).ConfigureAwait(false));
        }

        // Zuordnung je Teil und Set; wie oft ein Set in der ganzen Reihe trifft (bei Gleichstand gewinnt das Set des Rests,
        // z. B. „TV Collection“ statt „Collection“ für das Sammlungsposter einer Serien-Sammlung)
        var done = new HashSet<Guid>();
        var perPart = new List<(ReihePart Part, List<PosterMember> Targets, List<(TpdbSet Set, Dictionary<Guid, TpdbCard> Map)> Maps)>();
        foreach (var p in parts)
        {
            var targets = p.Targets.Where(m => done.Add(m.Item.Id)).ToList();
            var ids = targets.Select(m => m.Item.Id).ToHashSet();
            perPart.Add((p, targets, sets.Select(set => (set, SetMapper.Map(set.Posters, p.Group, p.TpdbName, p.TpdbYear, _svc.Matcher, p.Check)
                .Where(kv => ids.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value))).ToList()));
        }

        var usage = sets.ToDictionary(x => x.Id, x => perPart.Sum(pp => pp.Maps.Where(m => m.Set.Id == x.Id).Sum(m => m.Map.Count)));

        // schon gleich? Herkunft (Set-ID + Dateiname), sonst Bildvergleich – nur wo das jetzige Poster schon von diesem Ersteller ist
        async Task<bool> SameAsync(PosterMember m, TpdbSet set, TpdbCard card)
        {
            var rec = _svc.CurrentRecord(m.Item);
            if (rec is not null && rec.PackId == "tpdb:" + set.Id && rec.File == card.Title)
            {
                return true;
            }

            if (!m.Covered || !string.Equals(m.Creator, uploader, StringComparison.OrdinalIgnoreCase) || card.Preview is null)
            {
                return false;
            }

            var pv = await _tpdb.PreviewAsync(card.Preview, ct).ConfigureAwait(false);
            return pv is not null && PosterService.LooksSame(m.Item, "tpdb:" + card.PosterId, () => pv);
        }

        // je Element: ist eines seiner Sets schon gesetzt, bleibt es dabei; sonst das Set mit den meisten Treffern im Teil
        var rows = new List<(ReihePart Part, PosterMember Member, TpdbSet? Set, TpdbCard? Card, bool Same)>();
        foreach (var (p, targets, maps) in perPart)
        {
            var ordered = maps.OrderByDescending(x => x.Map.Count).ThenByDescending(x => usage[x.Set.Id]).ToList();
            var picks = await Task.WhenAll(targets.Select(async m =>
            {
                var cands = ordered.Where(x => x.Map.ContainsKey(m.Item.Id)).Select(x => (x.Set, Card: x.Map[m.Item.Id])).ToList();
                foreach (var c in cands)
                {
                    if (await SameAsync(m, c.Set, c.Card).ConfigureAwait(false))
                    {
                        return (p, m, (TpdbSet?)c.Set, (TpdbCard?)c.Card, true);
                    }
                }

                return cands.Count > 0 ? (p, m, (TpdbSet?)cands[0].Set, (TpdbCard?)cands[0].Card, false) : (p, m, (TpdbSet?)null, (TpdbCard?)null, false);
            })).ConfigureAwait(false);
            rows.AddRange(picks);
        }

        ImageTools.SaveSignatures();
        var same = rows.Where(r => r.Same).Select(r => r.Member.Item.Id).ToHashSet();

        string Label(ReihePart p, PosterMember m) => p.OnlyMain ? Localizer.T("label.collectionPoster") : p.Group.Kind == "Serie" ? $"{p.Group.Item.Name} · {m.Label}" : p.Group.Item.Name;
        var needed = rows.Where(r => !r.Member.Specials).ToList();
        var missing = needed.Where(r => r.Card is null).Select(r => Label(r.Part, r.Member)).ToList();
        var plan = rows.Where(r => r.Card is not null && !same.Contains(r.Member.Item.Id))
            .GroupBy(r => (r.Part.Group.Item.Id, r.Set!.Id))
            .Select(x => new
            {
                itemId = x.Key.Item1,
                titleId = x.First().Part.TitleId,
                setId = x.Key.Item2,
                setTitle = x.First().Set!.Title,
                posterIds = x.Select(r => r.Card!.PosterId).Distinct().ToList(),
                labels = x.Select(r => Label(r.Part, r.Member)).ToList(),
            }).ToList();

        return Json(new
        {
            uploader,
            account = Session.LoggedInAs,
            covered = needed.Count - missing.Count,
            needed = needed.Count,
            complete = needed.Count > 0 && missing.Count == 0,
            same = needed.Count(r => same.Contains(r.Member.Item.Id)),
            todo = plan.Sum(x => x.posterIds.Count),
            changes = rows.Where(r => r.Card is not null && !r.Same).Select(r => new
            {
                memberId = r.Member.Item.Id,
                groupId = r.Part.Group.Item.Id,
                titleId = r.Part.TitleId,
                setId = r.Set!.Id,
                posterId = r.Card!.PosterId,
                label = Label(r.Part, r.Member),
                tag = _svc.CurrentTag(r.Member.Item),
                creator = r.Member.Covered ? r.Member.Creator : null,
                preview = r.Card!.Preview,
                setTitle = r.Set!.Title,
            }),
            missing,
            sets = sets.Select(x => new { setId = x.Id, title = x.Title, url = TpdbSession.SetUrl(x.Id), used = rows.Count(r => r.Set?.Id == x.Id) })
                .Where(x => x.used > 0).OrderByDescending(x => x.used),
            parts = parts.Select(p => new
            {
                itemId = p.Group.Item.Id,
                name = p.Name,
                kind = p.OnlyMain ? "Sammlung" : p.Group.Kind,
                titleId = p.TitleId,
                uncertain = !p.Check.Usable,
                needed = rows.Count(r => r.Part == p && !r.Member.Specials),
                covered = rows.Count(r => r.Part == p && !r.Member.Specials && r.Card is not null),
                same = rows.Count(r => r.Part == p && !r.Member.Specials && r.Same),
                todo = rows.Count(r => r.Part == p && r.Card is not null && !same.Contains(r.Member.Item.Id)),
                missing = rows.Where(r => r.Part == p && !r.Member.Specials && r.Card is null).Select(r => p.OnlyMain ? Localizer.T("label.collectionPoster") : r.Member.Label).ToList(),
                tag = _svc.CurrentTag(p.Group.Item),
                preview = rows.FirstOrDefault(r => r.Part == p && r.Member.Item.Id.Equals(p.Group.Item.Id)).Card?.Preview,
            }),
            plan,
        });
    });

    private static JsonResult Json(object o) => new(o, JellyPosterController.Json);

    private static JsonResult Fail(string message, int code = 400) => new(new { error = message }, JellyPosterController.Json) { StatusCode = code };

    // Die eingestellte Sprache, wenn ThePosterDB sie für diesen Titel anbietet (sonst lohnt die zusätzliche Abfrage nicht).
    [SuppressMessage("Globalization", "CA1308:Normalize strings to uppercase", Justification = "Sprachkürzel sind auf ThePosterDB kleingeschrieben.")]
    private static string? PreferredLanguage(TpdbTitlePage head)
    {
        var l = (JellyPosterPlugin.Instance?.Configuration.TpdbLanguage ?? string.Empty).Trim().ToLowerInvariant();
        return TpdbSession.IsLanguage(l) && head.Languages.Contains(l) ? l : null;
    }

    private static HashSet<string> PreferredCreators() =>
        (JellyPosterPlugin.Instance?.Configuration.PreferredCreators ?? string.Empty)
            .Split(CreatorSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    // Teile einer Sammlung mit ihren ThePosterDB-Titeln und den beliebtesten Postern (Titelseiten nach Likes, Seite 1–2).
    private async Task<List<ReihePart>?> ReihePartsAsync(Guid itemId, CancellationToken ct)
    {
        var g = Group(itemId);
        if (g is null || g.Item is not BoxSet || g.Members.Count < 2)
        {
            return null;
        }

        var s = Session;
        var parts = new List<ReihePart>();
        foreach (var item in g.Members.Select(m => m.Item))
        {
            var own = item.Id.Equals(g.Item.Id);
            var pg = own ? g : _origins.For(item);
            if (pg is null)
            {
                continue;
            }

            var (_, chosen, _, _) = await TpdbFinder.ResolveAsync(s, item, ct, _choices.Get(item.Id)).ConfigureAwait(false);
            var cards = new List<TpdbCard>();
            TpdbTitlePage? p1 = null;
            if (chosen is not null)
            {
                p1 = await s.TitlePageAsync(chosen.Id, 1, null, ct, "Likes").ConfigureAwait(false);
                cards.AddRange(p1.Cards);
                if (p1.More)
                {
                    var p2 = await s.TitlePageAsync(chosen.Id, 2, null, ct, "Likes").ConfigureAwait(false);
                    cards.AddRange(p2.Cards.Where(c => cards.All(x => x.PosterId != c.PosterId)));
                }
            }

            parts.Add(new ReihePart(pg, own, chosen?.Id, p1?.Name, p1?.Year, p1 is null ? SeasonCheck.None : SeasonCheck.For(pg, p1, chosen!.Id, _maps), cards));
        }

        return parts;
    }

    // Karten (Poster der Titelseite), deren Set die jetzigen Poster geliefert hat: laut Herkunft (Set-ID) oder – bei Importen ohne
    // Set-ID, wenn ein Ersteller dasselbe Set in zwei Fassungen hat – per Bildvergleich mit dem Hauptposter. Geprüft werden nur
    // Karten des bisherigen Erstellers (wenige Vorschaubilder vom öffentlichen CDN).
    private async Task<HashSet<string>> CurrentSetsAsync(PosterGroup g, List<TpdbCard> cards, CancellationToken ct)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (g.Origin is null)
        {
            return result;
        }

        var main = g.Members[0];
        var bySetId = g.Members.Select(m => _svc.CurrentRecord(m.Item)?.PackId).Where(p => p is not null && p.StartsWith("tpdb:", StringComparison.Ordinal))
            .Select(p => p![5..]).ToHashSet(StringComparer.Ordinal);
        var mine = cards.Where(c => string.Equals(c.Uploader, g.Origin, StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var c in mine.Where(c => c.SetId is not null && bySetId.Contains(c.SetId)))
        {
            result.Add(c.PosterId);
        }

        if (result.Count > 0 || !main.Covered)
        {
            return result;
        }

        foreach (var c in mine.Where(c => c.Preview is not null).Take(6))
        {
            var pv = await _tpdb.PreviewAsync(c.Preview!, ct).ConfigureAwait(false);
            if (pv is not null && PosterService.LooksSame(main.Item, "tpdb:" + c.PosterId, () => pv))
            {
                result.Add(c.PosterId);
            }
        }

        ImageTools.SaveSignatures();
        return result;
    }

    private PosterGroup? Group(Guid itemId)
    {
        var item = _libraryManager.GetItemById(itemId);
        return item is null ? null : _origins.For(item);
    }

    // Name, Jahr und Staffel-Zählung des ThePosterDB-Titels (aus der zwischengespeicherten Titelseite).
    private async Task<(string? Name, string? Year, SeasonCheck Check)> TitleContext(TpdbSession s, PosterGroup g, string? titleId, CancellationToken ct)
    {
        if (titleId is null)
        {
            return (null, null, SeasonCheck.None);
        }

        var p = await s.TitlePageAsync(titleId, 1, null, ct, "Likes").ConfigureAwait(false);
        return (p.Name, p.Year, SeasonCheck.For(g, p, titleId, _maps));
    }

    private object SeasonJson(PosterGroup g, SeasonCheck c) => new
    {
        mismatch = c.Mismatch,
        manual = c.Manual,
        usable = c.Usable,
        theirs = c.Theirs,
        map = c.Map,
        ours = g.Members.Select(m => m.Item).OfType<Season>().Where(x => x.IndexNumber is > 0).Select(x => new
        {
            number = x.IndexNumber,
            episodes = _libraryManager.GetCount(new MediaBrowser.Controller.Entities.InternalItemsQuery
            {
                ParentId = x.Id,
                IncludeItemTypes = [Jellyfin.Data.Enums.BaseItemKind.Episode],
                IsVirtualItem = false,
            }),
            tpdb = c.ToTpdb(x.IndexNumber!.Value),
        }),
    };

    private async Task<ActionResult> Guard(Func<Task<ActionResult>> action)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested)
        {
            // Browser hat die Anfrage abgebrochen (Ansicht verlassen) – kein Fehler, nicht als ERR loggen.
            if (_logger.IsEnabled(LogLevel.Debug))
            {
                _logger.RequestAborted(Request.Path);
            }

            return new EmptyResult();
        }
        catch (TaskCanceledException ex) when (ex.InnerException is TimeoutException)
        {
            return Fail(Localizer.T("err.timeout"), 504);
        }
        catch (HttpRequestException ex) when (ex.InnerException is TimeoutException)
        {
            return Fail(Localizer.T("err.timeout"), 504);   // Antwort kam nicht rechtzeitig vollständig an
        }
        catch (InvalidOperationException ex)
        {
            return Fail(ex.Message);
        }
        catch (InvalidDataException ex)
        {
            return Fail(ex.Message);   // Bild nicht lesbar oder zu groß
        }
        catch (HttpRequestException ex)
        {
            _logger.TpdbRequestFailed(ex);
            return Fail(ex.StatusCode is null ? Localizer.T("err.unreachable") : ex.Message, 502);
        }
    }

    /// <summary>
    /// Ein Teil der Reihe: die Sammlung selbst (nur ihr eigenes Poster) oder eine Serie bzw. ein Film darin.
    /// </summary>
    /// <param name="Group">Die Gruppe des Teils.</param>
    /// <param name="OnlyMain">Ein Wert, der angibt, ob nur das Hauptposter zählt (die Sammlung selbst).</param>
    /// <param name="TitleId">Die ThePosterDB-Titel-ID.</param>
    /// <param name="TpdbName">Der Name auf ThePosterDB.</param>
    /// <param name="TpdbYear">Das Jahr auf ThePosterDB.</param>
    /// <param name="Check">Die Staffel-Zählung.</param>
    /// <param name="Cards">Die beliebtesten Poster der Titelseite.</param>
    private sealed record ReihePart(PosterGroup Group, bool OnlyMain, string? TitleId, string? TpdbName, string? TpdbYear, SeasonCheck Check, List<TpdbCard> Cards)
    {
        /// <summary>
        /// Holt die Elemente, die ein Poster brauchen.
        /// </summary>
        public List<PosterMember> Targets => OnlyMain ? Group.Members.Take(1).ToList() : Group.Members;

        /// <summary>
        /// Holt den Namen für die Anzeige.
        /// </summary>
        public string Name => OnlyMain ? Localizer.T("label.collectionPoster") : Group.Item.Name;
    }
}
