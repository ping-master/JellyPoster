using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Die ThePosterDB-Sitzung des Servers – eine Anmeldung für alle.
/// Das Passwort wird nur zum Anmelden benutzt und nie gespeichert; gespeichert werden nur die Sitzungs-Cookies
/// („angemeldet bleiben“). Höflich: global höchstens eine Seitenanfrage pro Sekunde, Seiten 30 min im Cache.
/// </summary>
internal sealed class TpdbSession : IDisposable
{
    /// <summary>
    /// Die Startadresse von ThePosterDB.
    /// </summary>
    public const string Base = "https://theposterdb.com";

    // Sammlungen haben keine Jahreszahl hinter dem Namen.
    private static readonly Regex SearchHit = new(@"href=""https://theposterdb\.com/posters/(\d+)""[^>]*>\s*<strong>([^<]*)</strong>(?:\s*\(([^)]*)\))?", RegexOptions.Compiled);
    private static readonly Regex SeasonSelect = new(@"<select[^>]*name=""season""[^>]*>(.*?)</select>", RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex SeasonOption = new(@"<option[^>]*value=""([^""]*)""[^>]*>([^<]*)</option>", RegexOptions.Compiled);
    private static readonly Regex LanguageSelect = new(@"<select[^>]*name=""language""[^>]*>(.*?)</select>", RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex LanguageCode = new(@"^(txt|[a-z]{2,3}(-[a-z0-9]{2,8})?)$", RegexOptions.Compiled);

    // Das Herz schickt die Seite per Skript: $.post(".../api/handle/like/poster", {_token: "…", api_token: "…", poster: poster}).
    private static readonly Regex LikeCall = new(@"\$\.post\(""(https://theposterdb\.com/api/handle/like/poster)"",\s*\{\s*_token:\s*""([^""]+)"",\s*api_token:\s*""([^""]+)""", RegexOptions.Compiled);
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly TimeSpan MaxWait = TimeSpan.FromMinutes(2);   // längere Pausen nicht abwarten, sondern sofort melden

    // Grenzen fürs Lesen einer Antwort: HttpClient.Timeout gilt bei ResponseHeadersRead nur bis zu den Kopfzeilen, eine still
    // abgerissene Verbindung hinge sonst beim Empfangen unbegrenzt – und eine übergroße Antwort landete ganz im Speicher.
    private static readonly (long Bytes, TimeSpan Time) PageLimit = (10L * 1024 * 1024, TimeSpan.FromMinutes(2));
    private static readonly (long Bytes, TimeSpan Time) PosterLimit = (ImageTools.MaxFileBytes, TimeSpan.FromMinutes(5));
    private static DateTime _last = DateTime.MinValue;
    private static DateTime _pausedUntil = DateTime.MinValue;   // ThePosterDB bremst (429 bzw. Kontingent aufgebraucht)

    private readonly HttpClient _http;
    private readonly CookieContainer _cookies = new();
    private readonly ILogger _logger;
    private readonly string? _file;
    private readonly SemaphoreSlim _loginLock = new(1, 1);
    private readonly object _saveLock = new();   // Speichern und Löschen der Sitzungsdatei nacheinander
    private readonly Dictionary<string, (DateTime At, string Html)> _pages = new(StringComparer.Ordinal);
    private string? _lastPage;
    private string? _loggedInAs;

    // Erweiterte Suche (nach TVDB-/TMDb-/IMDb-ID) gibt es nur mit „TPDb Pro“; ohne Pro leitet die Seite im Kreis um.
    // null = noch nicht probiert, false = nicht verfügbar (bis zur nächsten Anmeldung nicht mehr fragen).
    private bool? _idSearch;

    /// <summary>
    /// Initialisiert eine neue Instanz der <see cref="TpdbSession"/> Klasse und stellt gespeicherte Cookies wieder her.
    /// </summary>
    /// <param name="logger">Der Logger.</param>
    /// <param name="file">Die Datei für die Sitzungs-Cookies; <c>null</c> = nichts speichern.</param>
    public TpdbSession(ILogger logger, string? file)
    {
        _logger = logger;
        _file = file;
        var handler = new SocketsHttpHandler
        {
            CookieContainer = _cookies,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 5,   // Umleitungsschleifen nicht 50-mal durchlaufen
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        };
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(5) };
        _http.DefaultRequestHeaders.Accept.ParseAdd("text/html,application/xhtml+xml,application/xml;q=0.9,image/avif,image/webp,*/*;q=0.8");
        _http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en-US,en;q=0.9");
        _http.DefaultRequestHeaders.Add("Upgrade-Insecure-Requests", "1");
        Restore();
    }

    /// <summary>
    /// Holt den angemeldeten Kontonamen; <c>null</c> = nicht angemeldet.
    /// </summary>
    public string? LoggedInAs => _loggedInAs;

    /// <summary>
    /// Holt einen Wert, der angibt, ob die Suche nach IDs verfügbar ist (<c>null</c> = noch unbekannt, <c>false</c> = nur mit TPDb Pro).
    /// </summary>
    public bool? IdSearch => _loggedInAs is null ? false : _idSearch;

    /// <summary>
    /// Baut die Adresse einer Titelseite.
    /// </summary>
    /// <param name="titleId">Die Titel-ID.</param>
    /// <param name="page">Die Seitennummer.</param>
    /// <param name="season">Der Staffel-Filter: <c>null</c> oder „n“ = Serienposter, „0“ = Specials, „1“ … = Staffel.</param>
    /// <param name="sort">Die Sortierung (Likes, Downloads, Views, Recent); sonst die Standardsortierung.</param>
    /// <param name="language">Der Sprachfilter („txt“ = textlos, „de“ …); <c>null</c> = alle Sprachen.</param>
    /// <returns>Die Adresse.</returns>
    public static string TitleUrl(string titleId, int page = 1, string? season = null, string? sort = null, string? language = null)
    {
        var q = new List<string>();

        // wie das Filterformular der Website: „Textless“ setzt dort beide Felder
        if (IsLanguage(language))
        {
            if (language == "txt")
            {
                q.Add("textless=Textless");
            }

            q.Add("language=" + language);
        }

        if (!string.IsNullOrEmpty(season) && season != "n")
        {
            q.Add("season=" + Uri.EscapeDataString(season));
        }

        if (sort is "Likes" or "Downloads" or "Views" or "Recent")
        {
            q.Add("sort=" + sort);
        }

        if (page > 1)
        {
            q.Add(string.Create(CultureInfo.InvariantCulture, $"page={page}"));
        }

        return $"{Base}/posters/{titleId}" + (q.Count > 0 ? "?" + string.Join('&', q) : string.Empty);
    }

    /// <summary>
    /// Prüft ein Sprachkürzel für den Sprachfilter („txt“ = textlos, sonst z. B. „de“ oder „pt-br“).
    /// </summary>
    /// <param name="code">Das Kürzel.</param>
    /// <returns><c>true</c>, wenn es gültig ist.</returns>
    public static bool IsLanguage([NotNullWhen(true)] string? code) => code is not null && LanguageCode.IsMatch(code);

    /// <summary>
    /// Baut die Adresse einer Set-Seite.
    /// </summary>
    /// <param name="setId">Die Set-ID.</param>
    /// <param name="page">Die Seitennummer.</param>
    /// <returns>Die Adresse.</returns>
    public static string SetUrl(string setId, int page = 1) =>
        $"{Base}/set/{setId}" + (page > 1 ? string.Create(CultureInfo.InvariantCulture, $"?page={page}") : string.Empty);

    /// <summary>
    /// Meldet den Server bei ThePosterDB an („angemeldet bleiben“); das Passwort wird nicht gespeichert.
    /// </summary>
    /// <param name="login">Der Benutzername oder die E-Mail-Adresse.</param>
    /// <param name="password">Das Passwort.</param>
    /// <param name="ct">Das Abbruch-Token.</param>
    /// <returns><c>true</c>, wenn die Anmeldung geklappt hat.</returns>
    public async Task<bool> LoginAsync(string login, string password, CancellationToken ct)
    {
        await _loginLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var page = await GetHtmlAsync(Base + "/login", false, ct).ConfigureAwait(false);
            var token = Regex.Match(page, @"name=""_token""\s+value=""([^""]+)""").Groups[1].Value;
            if (token.Length == 0)
            {
                _logger.LoginFormWithoutToken();
                return false;
            }

            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["_token"] = token,
                ["login"] = login.Trim(),
                ["password"] = password,
                ["remember"] = "on",
            });
            using var req = new HttpRequestMessage(HttpMethod.Post, Base + "/login") { Content = form };
            req.Headers.Referrer = new Uri(Base + "/login");
            req.Headers.Add("Origin", Base);
            using var res = await SendAsync(req, ct).ConfigureAwait(false);
            if (res.StatusCode == HttpStatusCode.TooManyRequests)
            {
                EnsureOk(res);   // gebremst ist nicht „falsches Passwort“
            }

            await BufferAsync(res, PageLimit, ct).ConfigureAwait(false);
            var html = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var final = res.RequestMessage?.RequestUri?.AbsolutePath ?? "/login";
            if (res.IsSuccessStatusCode && !final.StartsWith("/login", StringComparison.Ordinal) && IsLoggedInPage(html))
            {
                _loggedInAs = login.Trim();
                _idSearch = null;
                lock (_pages)
                {
                    _pages.Clear();
                }

                Save();
                _logger.LoggedIn();
                return true;
            }

            _logger.LoginFailed((int)res.StatusCode, final);
            return false;
        }
        finally
        {
            _loginLock.Release();
        }
    }

    /// <summary>
    /// Meldet ab: verwirft alle Cookies, den Seiten-Cache und die gespeicherte Sitzung.
    /// </summary>
    public void Forget()
    {
        _loggedInAs = null;
        _idSearch = null;
        foreach (Cookie c in _cookies.GetAllCookies())
        {
            c.Expired = true;
        }

        lock (_pages)
        {
            _pages.Clear();
        }

        if (_file is not null)
        {
            lock (_saveLock)
            {
                if (File.Exists(_file))
                {
                    File.Delete(_file);
                }
            }
        }
    }

    /// <summary>
    /// Sucht Titel per Namen.
    /// </summary>
    /// <param name="term">Der Suchbegriff.</param>
    /// <param name="section">Der Bereich: „movies“, „collections“, sonst Serien.</param>
    /// <param name="ct">Das Abbruch-Token.</param>
    /// <returns>Die gefundenen Titel.</returns>
    public async Task<List<TpdbTitle>> SearchAsync(string term, string section, CancellationToken ct)
    {
        section = section is "movies" or "collections" ? section : "shows";
        var url = $"{Base}/search?term={Uri.EscapeDataString(term)}&section={section}";
        return ParseSearch(await GetHtmlAsync(url, true, ct).ConfigureAwait(false));
    }

    /// <summary>
    /// Erweiterte Suche nach TVDB-, TMDb- oder IMDb-ID – nur angemeldet und nur mit TPDb Pro.
    /// </summary>
    /// <param name="category">Die Kategorie der erweiterten Suche.</param>
    /// <param name="field">Das ID-Feld der erweiterten Suche.</param>
    /// <param name="id">Die gesuchte ID.</param>
    /// <param name="ct">Das Abbruch-Token.</param>
    /// <returns>Die gefundenen Titel; leer, wenn die Suche nicht verfügbar ist.</returns>
    public async Task<List<TpdbTitle>> SearchByIdAsync(string category, string field, string id, CancellationToken ct)
    {
        if (_loggedInAs is null || _idSearch == false)
        {
            return [];
        }

        var url = $"{Base}/search/advanced/results?category={Uri.EscapeDataString(category)}&term=&{field}={Uri.EscapeDataString(id)}";
        try
        {
            var hits = ParseSearch(await GetHtmlAsync(url, true, ct).ConfigureAwait(false));
            _idSearch = true;
            return hits;
        }
        catch (HttpRequestException ex) when (ex.StatusCode is { } sc && (int)sc is >= 300 and < 500 && sc != HttpStatusCode.TooManyRequests)
        {
            // Ohne Pro leitet die Seite im Kreis um (3xx) bzw. lehnt ab: bis zur nächsten Anmeldung nur noch nach Namen suchen.
            _idSearch = false;
            if (_logger.IsEnabled(LogLevel.Information))
            {
                _logger.IdSearchUnavailable(string.Create(CultureInfo.InvariantCulture, $"HTTP {(int)sc}"));
            }

            return [];
        }
        catch (HttpRequestException ex) when (ex.StatusCode is { } sc && (int)sc >= 500)
        {
            return [];   // Störung bei ThePosterDB: diesmal nach Namen suchen, die ID-Suche bleibt verfügbar
        }
    }

    /// <summary>
    /// Lädt eine Titelseite mit Staffel-Filter; liefert auch die Staffel-Auswahl der Seite.
    /// </summary>
    /// <param name="titleId">Die Titel-ID.</param>
    /// <param name="page">Die Seitennummer.</param>
    /// <param name="season">Der Staffel-Filter (siehe <see cref="TitleUrl"/>).</param>
    /// <param name="ct">Das Abbruch-Token.</param>
    /// <param name="sort">Die Sortierung.</param>
    /// <param name="language">Der Sprachfilter (siehe <see cref="TitleUrl"/>); die Karten tragen ihn mit.</param>
    /// <returns>Die Seite.</returns>
    /// <exception cref="ArgumentException">Die Titel- oder Staffel-ID ist ungültig.</exception>
    public async Task<TpdbTitlePage> TitlePageAsync(string titleId, int page, string? season, CancellationToken ct, string? sort = null, string? language = null)
    {
        if (!TpdbClient.IsId(titleId) || (season is not null && season != "n" && !TpdbClient.IsId(season)))
        {
            throw new ArgumentException("invalid ID", nameof(titleId));
        }

        language = IsLanguage(language) ? language : null;
        var html = await GetHtmlAsync(TitleUrl(titleId, page, season, sort, language), true, ct).ConfigureAwait(false);
        var seasons = new List<KeyValuePair<string, string>>();
        var sel = SeasonSelect.Match(html);
        if (sel.Success)
        {
            seasons.AddRange(SeasonOption.Matches(sel.Groups[1].Value)
                .Select(m => new KeyValuePair<string, string>(m.Groups[1].Value, WebUtility.HtmlDecode(m.Groups[2].Value).Trim())));
        }

        // Seitentitel „Breaking Bad (2008) Posters | TPDb“ bzw. „The Matrix Collection Posters | TPDb“.
        var pt = WebUtility.HtmlDecode(Regex.Match(html, @"<title>\s*([^<|]*?)\s+Posters\s*\|").Groups[1].Value).Trim();
        var ny = Regex.Match(pt, @"^(.*?)\s*\((\d{4})\)$");
        var cards = ParseCards(html);
        foreach (var c in cards)
        {
            c.Page = page;
            c.Language = language;
        }

        var lsel = LanguageSelect.Match(html);
        var languages = lsel.Success
            ? SeasonOption.Matches(lsel.Groups[1].Value).Select(m => m.Groups[1].Value).Where(v => v != "all" && IsLanguage(v)).Distinct().ToList()
            : new List<string>();

        string? name = pt.Length == 0 ? null : ny.Success ? ny.Groups[1].Value : pt;
        return new TpdbTitlePage(
            cards,
            html.Contains(string.Create(CultureInfo.InvariantCulture, $"page={page + 1}"), StringComparison.Ordinal),
            seasons,
            name,
            ny.Success ? ny.Groups[2].Value : null,
            languages);
    }

    /// <summary>
    /// Lädt ein Set mit allen Seiten (höchstens 15).
    /// </summary>
    /// <param name="setId">Die Set-ID.</param>
    /// <param name="fresh">Ein Wert, der angibt, ob der Seiten-Cache übergangen wird.</param>
    /// <param name="ct">Das Abbruch-Token.</param>
    /// <returns>Das Set.</returns>
    /// <exception cref="ArgumentException">Die Set-ID ist ungültig.</exception>
    public async Task<TpdbSet> SetAsync(string setId, bool fresh, CancellationToken ct)
    {
        if (!TpdbClient.IsId(setId))
        {
            throw new ArgumentException("invalid ID", nameof(setId));
        }

        var set = new TpdbSet { Id = setId };
        for (var page = 1; page <= 15; page++)
        {
            var html = await GetHtmlAsync(SetUrl(setId, page), !fresh, ct).ConfigureAwait(false);
            if (page == 1)
            {
                var t = WebUtility.HtmlDecode(Regex.Match(html, @"<title>\s*([^<]*?)\s*</title>").Groups[1].Value);
                var i = t.IndexOf(" Set By ", StringComparison.OrdinalIgnoreCase);
                set.Title = (i > 0 ? t[..i] : t.Split('|')[0]).Trim();
                var u = Regex.Match(html, @"by <a href=""https://theposterdb\.com/user/([^""/?]+)""").Groups[1].Value;
                set.Uploader = u.Length > 0 ? WebUtility.UrlDecode(u) : null;
            }

            var cards = ParseCards(html);
            foreach (var c in cards)
            {
                c.Page = page;
            }

            set.Posters.AddRange(cards.Where(c => set.Posters.All(p => p.PosterId != c.PosterId)));
            if (cards.Count == 0 || !html.Contains(string.Create(CultureInfo.InvariantCulture, $"?page={page + 1}"), StringComparison.Ordinal))
            {
                break;
            }
        }

        set.Uploader ??= set.Posters.FirstOrDefault()?.Uploader;
        return set;
    }

    /// <summary>
    /// Lädt ein einzelnes Poster über den Download-Link seiner Karte (wie der Klick im Browser) und liefert die Bilddaten.
    /// </summary>
    /// <param name="pageUrl">Die Set- oder Titelseite, auf der die Karte steht.</param>
    /// <param name="posterId">Die Poster-ID.</param>
    /// <param name="ct">Das Abbruch-Token.</param>
    /// <param name="reusePage">Ein Wert, der angibt, ob die Seite eben frisch geladen wurde (mehrere Poster derselben Seite nacheinander) und nicht erneut abgerufen wird.</param>
    /// <returns>Die Bilddaten und die Karte.</returns>
    /// <exception cref="InvalidOperationException">Nicht angemeldet, Poster nicht gefunden oder keine Bilddatei erhalten.</exception>
    public async Task<(byte[] Data, TpdbCard Card)> DownloadPosterAsync(string pageUrl, string posterId, CancellationToken ct, bool reusePage = false)
    {
        RequireLogin("err.loginToDownload");
        var card = ParseCards(await GetHtmlAsync(pageUrl, reusePage, ct).ConfigureAwait(false)).FirstOrDefault(c => c.PosterId == posterId)
                   ?? throw new InvalidOperationException(Localizer.T("err.posterNotOnPage"));
        var href = CheckHref(card.DownloadHref, "poster");
        using var req = new HttpRequestMessage(HttpMethod.Get, href);
        req.Headers.Referrer = new Uri(pageUrl);
        using var res = await SendAsync(req, ct).ConfigureAwait(false);
        await EnsureFileAsync(res, "err.pageInsteadOfImage", ct).ConfigureAwait(false);
        await BufferAsync(res, PosterLimit, ct).ConfigureAwait(false);
        var data = await res.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        if (!ImageTools.LooksLikeImage(data))
        {
            throw new InvalidOperationException(Localizer.T("err.noImage"));
        }

        Save();
        _logger.PosterDownloaded(posterId, card.Title, data.Length / 1024);
        return (data, card);
    }

    /// <summary>
    /// Lädt das ZIP eines Sets über den Link „Download Set Posters“ (wie der Klick im Browser) in eine Datei: ein Download statt
    /// eines je Poster. Zusatz-Sets („Additional Set“) haben ein eigenes ZIP mit eigenem Link.
    /// </summary>
    /// <param name="pageUrls">Die Seiten, auf denen der Link stehen kann (die erste mit Link gilt).</param>
    /// <param name="zipSetId">Die ID des Sets, dessen ZIP geladen wird.</param>
    /// <param name="file">Die Zieldatei.</param>
    /// <param name="maxBytes">Die Höchstgröße; größere ZIPs werden abgebrochen.</param>
    /// <param name="ct">Das Abbruch-Token.</param>
    /// <returns>Die Größe in Bytes.</returns>
    /// <exception cref="InvalidOperationException">Nicht angemeldet, Link nicht gefunden oder statt des ZIPs eine Seite erhalten.</exception>
    /// <exception cref="InvalidDataException">Das ZIP ist größer als erlaubt.</exception>
    /// <exception cref="IOException">Zeitüberschreitung oder Schreibfehler.</exception>
    public async Task<long> DownloadSetZipAsync(IReadOnlyList<string> pageUrls, string zipSetId, string file, long maxBytes, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(pageUrls);
        RequireLogin("err.loginToDownload");
        string? href = null, pageUrl = null;
        foreach (var url in pageUrls)
        {
            href = SetZipHref(await GetHtmlAsync(url, true, ct).ConfigureAwait(false), zipSetId);
            if (href is not null || _loggedInAs is null)
            {
                pageUrl = url;
                break;
            }
        }

        var full = CheckHref(href, "set");
        using var req = new HttpRequestMessage(HttpMethod.Get, full);
        req.Headers.Referrer = new Uri(pageUrl ?? pageUrls[0]);
        using var res = await SendAsync(req, ct).ConfigureAwait(false);
        await EnsureFileAsync(res, "err.pageInsteadOfZip", ct).ConfigureAwait(false);

        if (res.Content.Headers.ContentLength > maxBytes)
        {
            throw new InvalidDataException(Localizer.T("err.zipTooLarge"));
        }

        // Große Sets brauchen über LTE einige Minuten; hängt der Abruf, nicht ewig warten (Timeout des Clients gilt nur bis zu den Kopfzeilen).
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromMinutes(30));
        long total = 0;
        try
        {
            var src = await res.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
            await using (src.ConfigureAwait(false))
            {
                var dst = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous);
                await using (dst.ConfigureAwait(false))
                {
                    var buf = new byte[81920];
                    int n;
                    while ((n = await src.ReadAsync(buf, limit.Token).ConfigureAwait(false)) > 0)
                    {
                        total += n;
                        if (total > maxBytes)
                        {
                            throw new InvalidDataException(Localizer.T("err.zipTooLarge"));
                        }

                        await dst.WriteAsync(buf.AsMemory(0, n), limit.Token).ConfigureAwait(false);
                    }
                }
            }
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new IOException(Localizer.T("err.zipTimeout"), ex);
        }

        Save();
        return total;
    }

    /// <summary>
    /// „Gefällt mir“ wie ein Klick aufs Herz: Die Seite schickt dafür per Skript einen POST an /api/handle/like/poster
    /// (mit den Tokens aus der Seite). Das schaltet um; geliefert wird der neue Zustand.
    /// </summary>
    /// <param name="pageUrl">Die Set- oder Titelseite, auf der die Karte steht.</param>
    /// <param name="posterId">Die Poster-ID.</param>
    /// <param name="ct">Das Abbruch-Token.</param>
    /// <returns>Der neue Herz-Zustand.</returns>
    /// <exception cref="InvalidOperationException">Nicht angemeldet, kein Herz gefunden oder von ThePosterDB abgelehnt.</exception>
    public async Task<bool?> LikeAsync(string pageUrl, string posterId, CancellationToken ct)
    {
        RequireLogin("err.loginToRate");
        var html = await GetHtmlAsync(pageUrl, false, ct).ConfigureAwait(false);
        var call = LikeCall.Match(html);
        if (_loggedInAs is null || (call.Success && call.Groups[3].Value == "NLI"))
        {
            // Abgemeldet setzt die Website api_token "NLI" ein und sendet nie: dann auch hier nicht.
            Expire();
            throw new InvalidOperationException(Localizer.T("err.sessionExpired"));
        }

        var card = ParseCards(html).FirstOrDefault(c => c.PosterId == posterId);
        if (card?.Liked is null || !call.Success)
        {
            throw new InvalidOperationException(Localizer.T("err.noHeart"));
        }

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["_token"] = call.Groups[2].Value,
            ["api_token"] = call.Groups[3].Value,
            ["poster"] = posterId,
        });
        using var req = new HttpRequestMessage(HttpMethod.Post, call.Groups[1].Value) { Content = form };
        req.Headers.Referrer = new Uri(pageUrl);
        req.Headers.Add("Origin", Base);
        req.Headers.Add("X-Requested-With", "XMLHttpRequest");
        req.Headers.Accept.Clear();
        req.Headers.Accept.ParseAdd("application/json, text/javascript, */*; q=0.01");
        using var res = await SendAsync(req, ct).ConfigureAwait(false);
        await BufferAsync(res, PageLimit, ct).ConfigureAwait(false);
        var body = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        lock (_pages)
        {
            _pages.Remove(pageUrl);   // Seite zeigt sonst noch den alten Herz-Zustand
        }

        if ((int)res.StatusCode is 401 or 419)
        {
            Expire();
            throw new InvalidOperationException(Localizer.T("err.sessionExpired"));
        }

        if (!res.IsSuccessStatusCode || !Regex.IsMatch(body, @"""status""\s*:\s*""success"""))
        {
            _logger.LikeRejected(posterId, (int)res.StatusCode);
            throw new InvalidOperationException(Localizer.T("err.likeRejected"));
        }

        _logger.LikeToggled(posterId, card.Liked != true);
        return !card.Liked.Value;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _http.Dispose();
        _loginLock.Dispose();
    }

    /// <summary>
    /// Liest die Posterkarten einer Set- oder Titelseite.
    /// </summary>
    /// <param name="html">Das HTML der Seite.</param>
    /// <returns>Die Karten in Seitenreihenfolge.</returns>
    internal static List<TpdbCard> ParseCards(string html)
    {
        var list = new List<TpdbCard>();
        var parts = html.Split("class=\"hovereffect");
        for (var i = 1; i < parts.Length; i++)
        {
            var s = parts[i];
            var id = Regex.Match(s, @"data-poster-id=['""](\d+)['""]").Groups[1].Value;
            if (id.Length == 0)
            {
                continue;
            }

            var set = Regex.Match(s, @"/set/(\d+)""[^>]*title=""Posters in Set"">\s*(\d+)");
            var up = Regex.Match(s, @"/user/([^""/?]+)""").Groups[1].Value;
            var pv = Regex.Match(s, @"srcset=""(https://images\.theposterdb\.com/[^""]+?\.jpg)""").Groups[1].Value;
            list.Add(new TpdbCard
            {
                PosterId = id,
                Type = Regex.Match(s, @"data-poster-type=['""](\w+)['""]").Groups[1].Value,
                Title = WebUtility.HtmlDecode(Regex.Match(s, @"<p class=""p-0 mb-1 text-break"">([^<]*)</p>").Groups[1].Value).Trim(),
                Uploader = up.Length > 0 ? WebUtility.UrlDecode(up) : null,
                SetId = set.Success ? set.Groups[1].Value : null,
                SetCount = set.Success ? int.Parse(set.Groups[2].Value, CultureInfo.InvariantCulture) : 1,
                Preview = pv.Length > 0 ? pv : null,
                DownloadHref = Attr(s, "Download Poster", "href"),
                FileName = Attr(s, "Download Poster", "download"),
                Liked = LikeState(s),
            });
        }

        TpdbClient.RememberPreviews(list);
        return list;
    }

    // Höchstens eine Anfrage pro Sekunde (alle Sitzungen zusammen). Antwortet ThePosterDB mit 429 („zu viele Anfragen“), gilt die in
    // Retry-After verlangte Pause (2 s bis 1 h, ohne Angabe 30 s) für alle folgenden Anfragen. Bis 2 min wird gewartet und ein Abruf (GET)
    // höchstens zweimal wiederholt – Anmeldung und Herz (POST) nie; längere Pausen meldet jede Anfrage bis zum Ende sofort als 429, statt
    // vorher erneut zu fragen. Meldet X-RateLimit-Remaining ein aufgebrauchtes Kontingent, pausieren die nächsten Anfragen vorher von selbst.
    [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP011:Don't return disposed instance", Justification = "Jede Runde hat ihre eigene Antwort; verworfen wird nur die 429-Antwort dieser Runde, zurückgegeben nie eine verworfene.")]
    [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP017:Prefer using", Justification = "Die Antwort wird je nach Ergebnis zurückgegeben oder verworfen – using passt nicht.")]
    private static async Task<HttpResponseMessage> SendCoreAsync(HttpClient http, HttpRequestMessage req, ILogger logger, CancellationToken ct)
    {
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                var next = _last.AddSeconds(1) > _pausedUntil ? _last.AddSeconds(1) : _pausedUntil;
                var wait = next - DateTime.UtcNow;
                if (wait > MaxWait)
                {
                    throw Throttled(wait);   // lange Pause: nicht blockieren, sondern sofort melden
                }

                if (wait > TimeSpan.Zero)
                {
                    await Task.Delay(wait, ct).ConfigureAwait(false);
                }

                var res = attempt == 1
                    ? await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false)
                    : await SendCopyAsync(http, req, ct).ConfigureAwait(false);
                _last = DateTime.UtcNow;
                if (!Throttle(res, req.Method == HttpMethod.Get && attempt < 3, logger))
                {
                    return res;
                }

                res.Dispose();
            }
        }
        finally
        {
            Gate.Release();
        }
    }

    // Merkt sich die verlangte Pause; true = 429 und noch einmal versuchen.
    private static bool Throttle(HttpResponseMessage res, bool mayRetry, ILogger logger)
    {
        var pause = PauseFrom(res);
        if (res.StatusCode != HttpStatusCode.TooManyRequests)
        {
            if (pause is { } p)
            {
                _pausedUntil = _last + p;
                var secs = (int)Math.Ceiling(p.TotalSeconds);
                logger.TpdbQuotaPause(secs);
            }

            return false;
        }

        var w = pause ?? TimeSpan.FromSeconds(30);
        _pausedUntil = _last + w;
        var retry = mayRetry && w <= MaxWait;
        var seconds = (int)Math.Ceiling(w.TotalSeconds);
        logger.TpdbThrottled(seconds, retry);
        return retry;
    }

    // Ein schon gesendeter HttpRequestMessage lässt sich nicht noch einmal senden: für die Wiederholung eines GET neu anlegen.
    private static async Task<HttpResponseMessage> SendCopyAsync(HttpClient http, HttpRequestMessage req, CancellationToken ct)
    {
        using var copy = new HttpRequestMessage(HttpMethod.Get, req.RequestUri) { Version = req.Version, VersionPolicy = req.VersionPolicy };
        foreach (var h in req.Headers)
        {
            copy.Headers.TryAddWithoutValidation(h.Key, h.Value);
        }

        return await http.SendAsync(copy, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
    }

    // Wie lange ThePosterDB Pause verlangt: bei 429 immer, sonst nur wenn das Kontingent laut X-RateLimit-Remaining aufgebraucht ist.
    private static TimeSpan? PauseFrom(HttpResponseMessage res)
    {
        var tooMany = res.StatusCode == HttpStatusCode.TooManyRequests;
        var exhausted = res.Headers.TryGetValues("X-RateLimit-Remaining", out var rem)
            && int.TryParse(rem.FirstOrDefault(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var left) && left <= 0;
        if (!tooMany && !exhausted)
        {
            return null;
        }

        TimeSpan? t = null;
        if (res.Headers.RetryAfter is { } ra)
        {
            t = ra.Delta ?? (ra.Date is { } d ? d - DateTimeOffset.UtcNow : null);
        }

        if (t is null && res.Headers.TryGetValues("X-RateLimit-Reset", out var reset)
            && long.TryParse(reset.FirstOrDefault(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var unix))
        {
            t = DateTimeOffset.FromUnixTimeSeconds(unix) - DateTimeOffset.UtcNow;
        }

        var v = t ?? TimeSpan.FromSeconds(tooMany ? 30 : 15);
        return v < TimeSpan.FromSeconds(2) ? TimeSpan.FromSeconds(2) : v > TimeSpan.FromHours(1) ? TimeSpan.FromHours(1) : v;
    }

    private static bool IsLoggedInPage(string html) => html.Contains("/logout", StringComparison.Ordinal);

    private static List<TpdbTitle> ParseSearch(string html) =>
        SearchHit.Matches(html)
            .Select(m => new TpdbTitle(m.Groups[1].Value, WebUtility.HtmlDecode(m.Groups[2].Value).Trim(), m.Groups[3].Success && m.Groups[3].Value.Trim().Length > 0 ? m.Groups[3].Value.Trim() : "N/A"))
            .GroupBy(t => t.Id)
            .Select(g => g.First())
            .ToList();

    // Ein Attribut (href, download) des ersten Links mit diesem Tooltip.
    private static string? Attr(string html, string title, string attr)
    {
        var tag = Regex.Match(html, @"<a\b[^>]*title=""" + Regex.Escape(title) + @"""[^>]*>").Value;
        if (tag.Length == 0)
        {
            return null;
        }

        var h = Regex.Match(tag, @"(?<![\w-])" + attr + @"=""([^""]+)""").Groups[1].Value;
        return h.Length == 0 ? null : WebUtility.HtmlDecode(h);
    }

    // Der Link „Download Set Posters“ eines Sets: oben auf der Set-Seite bzw. bei „Additional Set“ für die Zusatz-Sets darunter.
    // Erkannt an der Adresse /set/download/<id>, nicht am Tooltip (der lautet je nach Seite mit oder ohne Fragezeichen).
    private static string? SetZipHref(string html, string zipSetId)
    {
        var want = Base + "/set/download/" + zipSetId;
        foreach (Match m in Regex.Matches(html, @"<a\b[^>]*>"))
        {
            var h = WebUtility.HtmlDecode(Regex.Match(m.Value, @"(?<![\w-])href=""([^""]+)""").Groups[1].Value);
            if (h == want || h == "/set/download/" + zipSetId)
            {
                return h;
            }
        }

        return null;
    }

    // Herz-Zustand der Karte: nur angemeldet ist das Herz eine Schaltfläche (Klasse „like“ mit data-like="true|false", auf die das Skript
    // der Website reagiert); abgemeldet zeigt die Seite ein bloßes Symbol – dann null, also nicht bewertbar.
    private static bool? LikeState(string card)
    {
        var m = Regex.Match(card, @"<i class=""([^""]*\bfa-heart\b[^""]*)""([^>]*)>");
        if (!m.Success)
        {
            return null;
        }

        var d = Regex.Match(m.Groups[2].Value, @"data-like=""(true|false)""");
        if (d.Success)
        {
            return d.Groups[1].Value == "true";
        }

        return Regex.IsMatch(m.Groups[1].Value, @"\blike\b") ? Regex.IsMatch(m.Groups[1].Value, @"\bfas\b") : null;
    }

    // Fehlerantwort von ThePosterDB als HttpRequestException mit deutschem Text; 429 mit der verbleibenden Pause.
    private static void EnsureOk(HttpResponseMessage res)
    {
        if (res.StatusCode == HttpStatusCode.TooManyRequests)
        {
            throw Throttled(_pausedUntil - DateTime.UtcNow);
        }

        if (!res.IsSuccessStatusCode)
        {
            throw new HttpRequestException(Localizer.T("err.http", ("code", (int)res.StatusCode)), null, res.StatusCode);
        }
    }

    private static HttpRequestException Throttled(TimeSpan left)
    {
        var min = Math.Max(1, (int)Math.Ceiling(left.TotalMinutes));
        return new HttpRequestException(Localizer.T("err.throttledWait", ("count", min)), null, HttpStatusCode.TooManyRequests);
    }

    // Die Antwort mit Frist und Größengrenze ganz einlesen; danach liest ReadAs…Async aus dem Puffer. Zeitüberschreitung kommt als
    // HttpRequestException (mit TimeoutException darin), eine zu große Antwort als InvalidOperationException – beides fangen die Aufrufer.
    private static async Task BufferAsync(HttpResponseMessage res, (long Bytes, TimeSpan Time) limit, CancellationToken ct)
    {
        if (res.Content.Headers.ContentLength > limit.Bytes)
        {
            throw new InvalidOperationException(Localizer.T("err.tooLarge"));
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(limit.Time);
        try
        {
            await res.Content.LoadIntoBufferAsync(limit.Bytes, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new HttpRequestException(Localizer.T("err.timeout"), new TimeoutException(ex.Message, ex));
        }
        catch (HttpRequestException ex) when (ex.HttpRequestError == HttpRequestError.ConfigurationLimitExceeded)
        {
            throw new InvalidOperationException(Localizer.T("err.tooLarge"), ex);   // mehr als die Grenze ohne Content-Length
        }
    }

    // Antwort auf einen Download prüfen: 401/419, Umleitung zur Anmeldung oder eine Seite ohne Abmelde-Link statt der Datei = Sitzung abgelaufen.
    private async Task EnsureFileAsync(HttpResponseMessage res, string notFileKey, CancellationToken ct)
    {
        var code = (int)res.StatusCode;
        if (code is 401 or 419 || res.RequestMessage?.RequestUri?.AbsolutePath.StartsWith("/login", StringComparison.Ordinal) == true)
        {
            Expire();
            throw new InvalidOperationException(Localizer.T("err.sessionExpired"));
        }

        EnsureOk(res);
        if (res.Content.Headers.ContentType?.MediaType is "text/html")
        {
            await BufferAsync(res, PageLimit, ct).ConfigureAwait(false);
            if (!IsLoggedInPage(await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false)))
            {
                Expire();
            }

            throw new InvalidOperationException(Localizer.T(_loggedInAs is null ? "err.sessionExpired" : notFileKey));
        }
    }

    private void Expire()
    {
        if (_loggedInAs is not null)
        {
            _logger.SessionExpired();
            _loggedInAs = null;
        }
    }

    // „Zum Herunterladen/Bewerten bitte oben … anmelden“ (Schlüssel err.loginToDownload bzw. err.loginToRate).
    private void RequireLogin(string key)
    {
        if (_loggedInAs is null)
        {
            throw new InvalidOperationException(Localizer.T(key));
        }
    }

    // Download-Link eines Posters („poster“) bzw. Sets („set“) prüfen.
    private string CheckHref(string? href, string kind)
    {
        if (href is null || href.Contains("/login", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(Localizer.T(_loggedInAs is null ? "err.sessionExpired" : kind == "set" ? "err.setLinkMissing" : "err.posterLinkMissing"));
        }

        var full = href.StartsWith('/') ? Base + href : href;
        if (!full.StartsWith(Base + "/", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(Localizer.T(kind == "set" ? "err.setLinkAddress" : "err.posterLinkAddress"));
        }

        return full;
    }

    // Browser-Kennung je Anfrage, damit eine Änderung in den Einstellungen sofort gilt (ohne neue Sitzung).
    private Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        req.Headers.UserAgent.Clear();
        req.Headers.UserAgent.ParseAdd(TpdbClient.UserAgentFor(_logger));
        return SendCoreAsync(_http, req, _logger, ct);
    }

    private async Task<string> GetHtmlAsync(string url, bool cache, CancellationToken ct)
    {
        if (cache)
        {
            lock (_pages)
            {
                if (_pages.TryGetValue(url, out var c) && DateTime.UtcNow - c.At < TimeSpan.FromMinutes(30))
                {
                    return c.Html;
                }
            }
        }

        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (_lastPage is not null && _lastPage != url)
        {
            req.Headers.Referrer = new Uri(_lastPage);   // wie beim Klick auf einen Link der vorigen Seite
        }

        using var res = await SendAsync(req, ct).ConfigureAwait(false);
        EnsureOk(res);
        _lastPage = url;
        await BufferAsync(res, PageLimit, ct).ConfigureAwait(false);
        var html = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (html.Contains("</html>", StringComparison.OrdinalIgnoreCase) && !IsLoggedInPage(html))
        {
            Expire();
        }

        lock (_pages)
        {
            if (_pages.Count > 400)
            {
                _pages.Clear();
            }

            _pages[url] = (DateTime.UtcNow, html);
        }

        return html;
    }

    // Sitzung speichern – nur Cookies, nie das Passwort; Datei nur für den Jellyfin-Benutzer lesbar (gleich so angelegt). Nacheinander
    // (gleichzeitige Downloads) und nicht mehr, wenn inzwischen abgemeldet wurde – sonst stünde eine gelöschte Sitzung wieder auf der Platte.
    private void Save()
    {
        if (_file is null)
        {
            return;
        }

        lock (_saveLock)
        {
            var account = _loggedInAs;
            if (account is null)
            {
                return;
            }

            var cookies = _cookies.GetAllCookies().Where(c => !c.Expired).Select(c => new StoredCookie
            {
                Name = c.Name,
                Value = c.Value,
                Domain = c.Domain,
                Path = c.Path,
                Expires = c.Expires,
                Secure = c.Secure,
                HttpOnly = c.HttpOnly,
            }).ToList();
            var json = JsonSerializer.SerializeToUtf8Bytes(new StoredSession { Account = account, Cookies = cookies });
            StateFile.WritePrivate(_file, json, () => _loggedInAs is not null);
        }
    }

    private void Restore()
    {
        if (_file is null || !File.Exists(_file))
        {
            return;
        }

        try
        {
            var s = JsonSerializer.Deserialize<StoredSession>(File.ReadAllText(_file));
            if (s is null)
            {
                return;
            }

            foreach (var c in s.Cookies.Where(c => c.Expires == DateTime.MinValue || c.Expires > DateTime.Now))
            {
                _cookies.Add(new Cookie(c.Name, c.Value, c.Path, c.Domain) { Expires = c.Expires, Secure = c.Secure, HttpOnly = c.HttpOnly });
            }

            _loggedInAs = s.Account;
        }
        catch (Exception ex) when (ex is JsonException or CookieException or IOException)
        {
            _logger.StoredSessionUnreadable(ex);
        }
    }
}
