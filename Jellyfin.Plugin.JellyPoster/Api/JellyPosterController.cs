using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellyPoster.Api;

/// <summary>
/// Bibliothek mit Poster-Stand, Detail eines Elements, Ausblenden, Original zurück.
/// </summary>
[ApiController]
[Route("JellyPoster")]
[Authorize(Policy = "RequiresElevation")]
[Language]
public class JellyPosterController : ControllerBase
{
    /// <summary>
    /// Die JSON-Einstellungen der Antworten (camelCase wie die Jellyfin-API).
    /// </summary>
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly PosterService _svc;
    private readonly Origins _origins;
    private readonly IgnoreList _ignore;
    private readonly ILibraryManager _libraryManager;
    private readonly ILogger<JellyPosterController> _logger;

    /// <summary>
    /// Initialisiert eine neue Instanz der <see cref="JellyPosterController"/> Klasse.
    /// </summary>
    /// <param name="svc">Der Poster-Dienst.</param>
    /// <param name="origins">Die Herkunft der Poster.</param>
    /// <param name="ignore">Die ausgeblendeten Elemente.</param>
    /// <param name="libraryManager">Die Bibliotheksverwaltung.</param>
    /// <param name="logger">Der Logger.</param>
    public JellyPosterController(PosterService svc, Origins origins, IgnoreList ignore, ILibraryManager libraryManager, ILogger<JellyPosterController> logger)
    {
        _svc = svc;
        _origins = origins;
        _ignore = ignore;
        _libraryManager = libraryManager;
        _logger = logger;
    }

    /// <summary>
    /// Die Texte der Plugin-Seite in einer Sprache (ergänzt um die englischen) – für die Übersetzung der Oberfläche.
    /// </summary>
    /// <param name="lang">Die gewünschte Sprache (Jellyfins Anzeigesprache, z. B. „de“ oder „pt-br“).</param>
    /// <returns>Die aufgelöste Sprache, die vorhandenen Sprachen und alle Texte.</returns>
    [HttpGet("Strings")]
    [SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "ASP.NET-Aktionen sind Instanzmethoden.")]
    public ActionResult Strings([FromQuery] string? lang)
    {
        var l = Localizer.Resolve(lang);
        return new JsonResult(new { lang = l, languages = Localizer.Languages.Order(StringComparer.Ordinal), strings = Localizer.Merged(l) }, Json);
    }

    /// <summary>
    /// Alle Serien, Filme und Sammlungen mit Poster-Stand: „einheitlich“/„gemischt“ (alles aus Sets), „luecke“ (teilweise,
    /// z. B. neue Staffel), „ohne“ (noch Standardbilder der Metadaten-Anbieter). Gefiltert wird in der Oberfläche.
    /// </summary>
    /// <returns>Alle Gruppen mit Poster-Stand.</returns>
    [HttpGet("Library")]
    public ActionResult Library()
    {
        _svc.Matcher.Invalidate();
        var list = _origins.Compute().Select(g =>
        {
            var missing = g.Missing;
            return new
            {
                id = g.Item.Id,
                name = g.Item.Name,
                sortName = g.Item.SortName,
                year = g.Item.ProductionYear,
                kind = g.Kind,
                status = g.Status,
                covered = g.CoveredCount,
                replaced = g.Members.Count(m => m.Replaced),
                total = g.Members.Count,
                missing = g.Status == "luecke" ? missing.Select(m => m.Label).Take(8) : Enumerable.Empty<string>(),
                missingCount = missing.Count,
                newer = g.Origin is not null && missing.Any(m => m.Item.DateCreated > g.Since),
                origin = g.Origin,
                ignored = _ignore.Contains(g.Item.Id),
                tag = _svc.CurrentTag(g.Item),
                lastAdded = g.LastAdded,
            };
        }).ToList();
        return new JsonResult(list, Json);
    }

    /// <summary>
    /// Ein Element mit allen Postern seiner Gruppe (Serienposter + Staffeln, Sammlung + Filme) und ihrer Herkunft.
    /// </summary>
    /// <param name="itemId">Die Element-ID.</param>
    /// <returns>Die Gruppe oder 404.</returns>
    [HttpGet("Item/{itemId}")]
    public ActionResult Item([FromRoute] Guid itemId)
    {
        var item = _libraryManager.GetItemById(itemId);
        var g = item is null ? null : _origins.For(item);
        if (g is null)
        {
            return NotFound();
        }

        return new JsonResult(GroupJson(g, _svc, _ignore), Json);
    }

    /// <summary>
    /// Blendet ein Element bei Vorschlägen und Automatik aus oder wieder ein.
    /// </summary>
    /// <param name="req">Element und ob es ausgeblendet wird.</param>
    /// <returns>204.</returns>
    [HttpPost("Ignore")]
    public ActionResult Ignore([FromBody] IgnoreRequest req)
    {
        ArgumentNullException.ThrowIfNull(req);
        _ignore.Set(req.ItemId, req.Ignore);
        return NoContent();
    }

    /// <summary>
    /// Setzt die Poster mehrerer Elemente auf den Stand vor dem Plugin zurück.
    /// </summary>
    /// <param name="req">Die Element-IDs.</param>
    /// <param name="ct">Das Abbruch-Token.</param>
    /// <returns>Zahl der zurückgesetzten Poster und Fehler.</returns>
    [HttpPost("Undo")]
    public async Task<ActionResult> Undo([FromBody] UndoRequest req, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(req);
        int ok = 0;
        var errors = new List<object>();
        foreach (var id in req.ItemIds)
        {
            try
            {
                var err = await _svc.UndoAsync(id, ct).ConfigureAwait(false);
                if (err is null)
                {
                    ok++;
                }
                else
                {
                    errors.Add(new { itemId = id, message = err });
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.UndoFailed(ex, id);
                errors.Add(new { itemId = id, message = ex.Message });
            }
        }

        return new JsonResult(new { ok, errors }, Json);
    }

    /// <summary>
    /// Baut die JSON-Darstellung einer Gruppe.
    /// </summary>
    /// <param name="g">Die Gruppe.</param>
    /// <param name="svc">Der Poster-Dienst.</param>
    /// <param name="ignore">Die ausgeblendeten Elemente.</param>
    /// <returns>Das JSON-Objekt.</returns>
    internal static object GroupJson(PosterGroup g, PosterService svc, IgnoreList ignore) => new
    {
        id = g.Item.Id,
        name = g.Item.Name,
        year = g.Item.ProductionYear,
        kind = g.Kind,
        status = g.Status,
        origin = g.Origin,
        originSet = g.OriginSet,
        ignored = ignore.Contains(g.Item.Id),
        covered = g.CoveredCount,
        total = g.Members.Count,
        series = g.Members.Count(m => m.Item is Series),
        members = g.Members.Select(m => new
        {
            id = m.Item.Id,
            label = m.Label,
            specials = m.Specials,
            tag = svc.CurrentTag(m.Item),
            covered = m.Covered,
            replaced = m.Replaced,
            creator = m.Creator,
            packName = m.PackName,
            hasBackup = PosterService.BackupFile(m.Item.Id) is not null,
        }),
    };
}
