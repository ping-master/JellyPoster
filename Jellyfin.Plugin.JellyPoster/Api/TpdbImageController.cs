using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellyPoster.Api;

/// <summary>
/// Liefert ThePosterDB-Originale für den Bildanbieter. Ohne Anmeldung erreichbar, weil Jellyfin das im Dialog gewählte Bild
/// selbst per HTTP lädt – geschützt durch die Signatur im Link (siehe <see cref="ImageLinks"/>).
/// </summary>
[ApiController]
[Route("JellyPoster/Bild")]
[AllowAnonymous]
public class TpdbImageController : ControllerBase
{
    private readonly ImageLinks _links;
    private readonly TpdbClient _tpdb;
    private readonly ILogger<TpdbImageController> _logger;

    /// <summary>
    /// Initialisiert eine neue Instanz der <see cref="TpdbImageController"/> Klasse.
    /// </summary>
    /// <param name="links">Die signierten Links.</param>
    /// <param name="tpdb">Der ThePosterDB-Zugriff (Vorschaubilder).</param>
    /// <param name="logger">Der Logger.</param>
    public TpdbImageController(ImageLinks links, TpdbClient tpdb, ILogger<TpdbImageController> logger)
    {
        _links = links;
        _tpdb = tpdb;
        _logger = logger;
    }

    /// <summary>
    /// Liefert zu einem signierten Link die Vorschau (Bildabruf des Browsers) bzw. das Original (etwa „In neuem Tab öffnen“).
    /// </summary>
    /// <param name="ct">Das Abbruch-Token.</param>
    /// <returns>Das Bild; 403 bei ungültigem Link, 502 wenn ThePosterDB es nicht liefert.</returns>
    [HttpGet("Original")]
    [ProducesResponseType(200)]
    [ProducesResponseType(403)]
    [ProducesResponseType(502)]
    public async Task<ActionResult> Original(CancellationToken ct)
    {
        var query = Request.Query.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        if (!ImageLink.TryParse(query, out var link, out var sig) || !_links.Verify(link!, sig))
        {
            _logger.ImageLinkRejected(LogLevel.Debug);   // ohne Anmeldung erreichbar: nicht das Log fluten lassen
            return StatusCode(403);
        }

        try
        {
            // Der Browser lädt die Adresse im Dialog „Bilder bearbeiten“ als Vorschau: dafür nur das (mitsignierte) Vorschaubild,
            // zwischengespeichert, ohne Download über die Sitzung. Ein Original gibt es für alles andere, etwa „In neuem Tab öffnen“ –
            // ohne dass es als gewählt gilt, und für einige Minuten zwischengespeichert.
            if (IsImageRequest() && link!.Preview is { } v)
            {
                var preview = await _tpdb.PreviewAsync(v, ct).ConfigureAwait(false);
                return preview is null ? NotFound() : File(preview, ImageTools.MimeType(preview));
            }

            var data = await _links.ViewAsync(link!, ct).ConfigureAwait(false);
            return File(data, ImageTools.MimeType(data));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            if (_logger.IsEnabled(LogLevel.Debug))
            {
                _logger.RequestAborted(Request.Path);
            }

            return new EmptyResult();
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException)
        {
            _logger.ProviderDownloadFailed(ex, link!.PosterId);
            return StatusCode(502);
        }
    }

    // Bildabruf eines Browsers (<img>, CSS-Hintergrund): Sec-Fetch-Dest „image“ oder ein Accept, das mit „image/“ beginnt.
    private bool IsImageRequest() =>
        string.Equals(Request.Headers["Sec-Fetch-Dest"].ToString(), "image", StringComparison.OrdinalIgnoreCase)
        || Request.Headers.Accept.ToString().StartsWith("image/", StringComparison.OrdinalIgnoreCase);
}
