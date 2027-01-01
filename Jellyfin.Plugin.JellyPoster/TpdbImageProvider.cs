using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Bildanbieter „ThePosterDB“ für den Dialog „Bilder bearbeiten“: die Poster der Titelseite nach Likes
/// (bei Staffeln mit Staffel-Filter und gespeicherter Staffel-Zuordnung). Braucht die Server-Anmeldung des Plugins.
/// Bei automatischen Aktualisierungen lädt er nur, wenn das in den Einstellungen eingeschaltet ist. Über eine Anfrage antwortet
/// er nur Admins: Jellyfin fragt die Bildanbieter für jeden angemeldeten Benutzer ab, übernehmen dürfen aber nur Admins – sonst
/// könnte jedes Konto ThePosterDB über die Anmeldung des Servers abfragen lassen und bekäme signierte Links auf Originale.
/// </summary>
public sealed class TpdbImageProvider : IRemoteImageProvider, IHasOrder
{
    /// <summary>
    /// Der Name des Bildanbieters in Jellyfin.
    /// </summary>
    public const string ProviderName = "ThePosterDB";

    private readonly TpdbClient _tpdb;
    private readonly Origins _origins;
    private readonly TitleChoices _choices;
    private readonly SeasonMaps _maps;
    private readonly ImageLinks _links;
    private readonly IHttpContextAccessor _http;
    private readonly ILogger<TpdbImageProvider> _logger;

    /// <summary>
    /// Initialisiert eine neue Instanz der <see cref="TpdbImageProvider"/> Klasse.
    /// </summary>
    /// <param name="tpdb">Der ThePosterDB-Zugang.</param>
    /// <param name="origins">Die Herkunft der Poster (für die Staffel-Zählung).</param>
    /// <param name="choices">Die von Hand gewählten Titel.</param>
    /// <param name="maps">Die gespeicherten Staffel-Zuordnungen.</param>
    /// <param name="links">Die signierten Links auf die Originale.</param>
    /// <param name="http">Die laufende Anfrage (wer fragt).</param>
    /// <param name="logger">Der Logger.</param>
    public TpdbImageProvider(TpdbClient tpdb, Origins origins, TitleChoices choices, SeasonMaps maps, ImageLinks links, IHttpContextAccessor http, ILogger<TpdbImageProvider> logger)
    {
        _http = http;
        _tpdb = tpdb;
        _origins = origins;
        _choices = choices;
        _maps = maps;
        _links = links;
        _logger = logger;
    }

    /// <inheritdoc />
    public string Name => ProviderName;

    /// <summary>
    /// Holt die Reihenfolge: nach den Standard-Anbietern, damit ThePosterDB bei automatischen Aktualisierungen nur Lücken füllt.
    /// </summary>
    public int Order => 100;

    /// <inheritdoc />
    public bool Supports(BaseItem item) => item is Movie or Series or Season or BoxSet;

    /// <inheritdoc />
    public IEnumerable<ImageType> GetSupportedImages(BaseItem item) => [ImageType.Primary];

    /// <inheritdoc />
    public async Task<IEnumerable<RemoteImageInfo>> GetImages(BaseItem item, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        var s = _tpdb.Session;
        if (s.LoggedInAs is null || item is Season { IndexNumber: null })
        {
            return [];
        }

        // Aus einer Anfrage heraus nur für Admins (Rolle „Administrator“ haben Admins und API-Schlüssel); ohne Anfrage –
        // automatische Aktualisierung, geplante Aufgabe – wie bisher.
        if (_http.HttpContext is { } ctx && !ctx.User.IsInRole("Administrator"))
        {
            return [];
        }

        try
        {
            BaseItem titleItem = item is Season { Series: Series series } ? series : item;
            var (_, chosen, _, p1) = await TpdbFinder.ResolveAsync(s, titleItem, cancellationToken, _choices.Get(titleItem.Id)).ConfigureAwait(false);
            if (chosen is null || p1 is null)
            {
                return [];
            }

            string? season = null;
            if (item is Season se)
            {
                var g = _origins.For(item);
                var n = se.IndexNumber!.Value;
                var theirs = g is null ? n : SeasonCheck.For(g, p1, chosen.Id, _maps).ToTpdb(n);
                if (theirs is null)
                {
                    return [];   // ThePosterDB zählt anders und es gibt keine Zuordnung – lieber nichts als falsche Staffel-Poster
                }

                season = theirs.Value.ToString(CultureInfo.InvariantCulture);
            }

            var cards = new List<TpdbCard>();
            for (var page = 1; page <= 2; page++)
            {
                var tp = await s.TitlePageAsync(chosen.Id, page, season, cancellationToken, "Likes").ConfigureAwait(false);
                cards.AddRange(tp.Cards.Where(c => cards.TrueForAll(x => x.PosterId != c.PosterId)));
                if (!tp.More)
                {
                    break;
                }
            }

            return cards.Where(c => c.Preview is not null).Select(c => new RemoteImageInfo
            {
                ProviderName = ProviderName,
                Type = ImageType.Primary,
                ThumbnailUrl = _links.Url(item.Id, chosen.Id, season, c.Page, c.PosterId, c.Preview!),
                Url = _links.Url(item.Id, chosen.Id, season, c.Page, c.PosterId, c.Preview!),
            }).ToList();
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or ArgumentException)
        {
            _logger.ProviderImagesFailed(ex, item.Name);
            return [];
        }
    }

    /// <inheritdoc />
    public async Task<HttpResponseMessage> GetImageResponse(string url, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (!ImageLink.TryParse(url, out var link, out var sig) || !_links.Verify(link!, sig))
        {
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        if (JellyPosterPlugin.Instance?.Configuration.ProviderInAutoRefresh != true)
        {
            _logger.ProviderAutomaticOff(link!.PosterId);
            return new HttpResponseMessage(HttpStatusCode.Forbidden);   // Jellyfin überspringt das Bild still
        }

        try
        {
            var data = await _links.DownloadAsync(link!, cancellationToken).ConfigureAwait(false);
            var content = new ByteArrayContent(data);
            content.Headers.ContentType = new MediaTypeHeaderValue(ImageTools.MimeType(data));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException)
        {
            _logger.ProviderDownloadFailed(ex, link!.PosterId);
            return new HttpResponseMessage(HttpStatusCode.Forbidden);
        }
    }
}
