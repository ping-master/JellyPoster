using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Verwaltet die eine Server-Sitzung bei ThePosterDB, den Set-Cache und die öffentlichen Vorschaubilder.
/// </summary>
public sealed class TpdbClient : IDisposable
{
    /// <summary>
    /// Die Adresse, unter der ThePosterDB die öffentlichen Vorschaubilder ausliefert.
    /// </summary>
    internal const string CdnPrefix = "https://images.theposterdb.com/";

    /// <summary>
    /// Die Chrome-Hauptversion der Vorgabe-Kennung, wenn der Bau keine gültige mitgibt. build.sh liest diesen Wert als Rückfall für
    /// Bauten ohne Netz – ab und zu anheben.
    /// </summary>
    internal const string FallbackChromeMajor = "159";

    // Vorschaubilder, die länger nicht gebraucht wurden, werden gelöscht; darüber hinaus höchstens so viel Platz (älteste zuerst).
    private const int PreviewKeepDays = 60;
    private const long PreviewCacheBytes = 1024L * 1024 * 1024;

    // So viele Vorschau-Adressen merkt sich das Plugin (siehe KnownPreviews), die ältesten fallen zuerst heraus.
    private const int MaxKnownPreviews = 20000;

    private static readonly Regex Digits = new(@"^\d{1,10}$", RegexOptions.Compiled);

    // Pfad eines Vorschaubilds auf dem CDN, z. B. /prod/public/images/posters/optimized/shows/123/season_2/<Hash>.jpg
    // (auch movies, collections, companies … und season_c).
    private static readonly Regex PreviewPath = new(
        @"^/prod/public/images/posters/optimized/[a-z_]{1,32}/[0-9]{1,10}/(?:season_[a-z0-9]{1,8}/)?[A-Za-z0-9]{8,128}\.jpg\z",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // Vorschau-Adressen, die das Plugin selbst von ThePosterDB gelesen hat (Karten einer Seite oder eines gespeicherten Sets):
    // Schlüssel aus dem Hash der Adresse, Wert = zuletzt gesehen. Nur diese lädt die Bild-Route ohne Anmeldung von außen nach.
    private static readonly ConcurrentDictionary<long, long> KnownPreviews = new();
    private static readonly object KnownTrimLock = new();
    private static string? _checkedUserAgent;
    private static string? _rejectedUserAgent;

    private readonly ILogger<TpdbClient> _logger;
    private readonly TpdbSession _session;
    private readonly HttpClient _cdn;
    private readonly SemaphoreSlim _cdnGate = new(4, 4);

    /// <summary>
    /// Initialisiert eine neue Instanz der <see cref="TpdbClient"/> Klasse.
    /// </summary>
    /// <param name="loggers">Die Logger-Fabrik.</param>
    public TpdbClient(ILoggerFactory loggers)
    {
        ArgumentNullException.ThrowIfNull(loggers);
        _logger = loggers.CreateLogger<TpdbClient>();
        _session = new TpdbSession(loggers.CreateLogger<TpdbSession>(), SessionFile);

        // Keine Umleitungen (die Adressen sind geprüft, eine Umleitung könnte anderswohin führen) und höchstens 10 MB je Vorschau
        // (sie sind rund 50 KB groß; die Antwort wird ganz gepuffert, die Grenze greift also).
        _cdn = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All, AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(60),
            MaxResponseContentBufferSize = 10 * 1024 * 1024,
        };
    }

    /// <summary>
    /// Holt die Browser-Kennung, wenn in den Einstellungen keine eingetragen ist: Chrome unter Windows in der Hauptversion, die
    /// build.sh beim Bau als aktuelle stabile ermittelt und als AssemblyMetadata „ChromeMajor“ mitgegeben hat (veraltete
    /// Chrome-Versionen gelten bei Cloudflare als Bot-Zeichen); fehlt sie oder ist sie ungültig, <see cref="FallbackChromeMajor"/>.
    /// </summary>
    internal static string DefaultUserAgent { get; } = ChromeUserAgent(
        typeof(TpdbClient).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "ChromeMajor")?.Value);

    /// <summary>
    /// Holt die eine ThePosterDB-Sitzung des Servers (eine Anmeldung pro Server, keine getrennten Logins).
    /// Sie gilt für alle Admins und für die geplante Aufgabe; die Cookies werden gespeichert, damit sie Neustarts überdauert.
    /// </summary>
    internal TpdbSession Session => _session;

    // Aufbau der Sets (welche Poster drin sind) – ändert sich selten, daher 7 Tage auf Platte.
    private static TimeSpan SetCacheTime => TimeSpan.FromDays(7);

    private static string CacheDir => Path.Combine(AppliedState.DataDir, "tpdb-cache");

    private static string SetDir => Path.Combine(AppliedState.DataDir, "tpdb-sets");

    // Die Sitzungs-Cookies der einen Server-Anmeldung (Passwort wird nie gespeichert).
    private static string SessionFile => Path.Combine(AppliedState.DataDir, "tpdb-sitzung.json");

    /// <inheritdoc />
    public void Dispose()
    {
        _session.Dispose();
        _cdn.Dispose();
        _cdnGate.Dispose();
    }

    /// <summary>
    /// Prüft, ob ein Text eine ThePosterDB-ID (nur Ziffern) ist.
    /// </summary>
    /// <param name="s">Der Text.</param>
    /// <returns><c>true</c>, wenn es eine ID ist.</returns>
    internal static bool IsId([NotNullWhen(true)] string? s) => s is not null && Digits.IsMatch(s);

    /// <summary>
    /// Bildet die Kennung eines Chrome unter Windows; nur eine Hauptversion aus 2–3 Ziffern ohne führende Null gilt, sonst
    /// <see cref="FallbackChromeMajor"/>.
    /// </summary>
    /// <param name="major">Die Hauptversion, z. B. „143“, oder <c>null</c>.</param>
    /// <returns>Die Kennung.</returns>
    internal static string ChromeUserAgent(string? major)
    {
        if (major is null || major.Length is < 2 or > 3 || major[0] == '0' || !major.All(char.IsAsciiDigit))
        {
            major = FallbackChromeMajor;
        }

        return "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/" + major + ".0.0.0 Safari/537.36";
    }

    /// <summary>
    /// Holt die Browser-Kennung aus den Einstellungen – oder die Vorgabe, wenn keine eingetragen oder die eingetragene kein gültiger
    /// User-Agent ist (sonst scheiterte jede Anfrage an ThePosterDB); eine ungültige wird einmal gemeldet.
    /// </summary>
    /// <param name="logger">Der Logger.</param>
    /// <returns>Die Kennung.</returns>
    internal static string UserAgentFor(ILogger logger)
    {
        var ua = JellyPosterPlugin.Instance?.Configuration.UserAgent?.Trim();
        if (string.IsNullOrEmpty(ua))
        {
            return DefaultUserAgent;
        }

        if (string.Equals(ua, _checkedUserAgent, StringComparison.Ordinal))
        {
            return ua;
        }

        using var probe = new HttpRequestMessage();
        if (probe.Headers.UserAgent.TryParseAdd(ua))
        {
            _checkedUserAgent = ua;
            return ua;
        }

        if (!string.Equals(ua, _rejectedUserAgent, StringComparison.Ordinal))
        {
            _rejectedUserAgent = ua;
            logger.UserAgentInvalid(ua);
        }

        return DefaultUserAgent;
    }

    /// <summary>
    /// Prüft die Adresse eines Vorschaubilds streng (https, genau images.theposterdb.com, ohne Port, Anmeldedaten, Abfrage und Anker, Pfad
    /// nach dem Schema des CDN) und liefert sie in einheitlicher Schreibweise – eine Datei je Bild, gleich wie die Adresse geschrieben ist.
    /// </summary>
    /// <param name="url">Die Adresse.</param>
    /// <returns>Die einheitliche Adresse oder <c>null</c>, wenn sie nicht passt.</returns>
    internal static string? CanonicalPreview(string? url)
    {
        if (url is null || url.Length > 512 || !Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal)
            || !string.Equals(uri.Host, "images.theposterdb.com", StringComparison.Ordinal)
            || !uri.IsDefaultPort || uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0
            || !PreviewPath.IsMatch(uri.AbsolutePath))
        {
            return null;
        }

        return CdnPrefix + uri.AbsolutePath[1..];
    }

    /// <summary>
    /// Merkt sich die Vorschau-Adressen von Karten, die das Plugin eben von ThePosterDB gelesen hat.
    /// </summary>
    /// <param name="cards">Die Karten.</param>
    internal static void RememberPreviews(IEnumerable<TpdbCard> cards)
    {
        var now = Environment.TickCount64;
        foreach (var c in cards)
        {
            if (CanonicalPreview(c.Preview) is { } canon)
            {
                KnownPreviews[KeyOf(Hash(canon))] = now;
            }
        }

        if (KnownPreviews.Count <= MaxKnownPreviews)
        {
            return;
        }

        lock (KnownTrimLock)
        {
            var excess = KnownPreviews.Count - (MaxKnownPreviews * 3 / 4);
            if (excess > 0)
            {
                foreach (var key in KnownPreviews.OrderBy(kv => kv.Value).Take(excess).Select(kv => kv.Key).ToList())
                {
                    KnownPreviews.TryRemove(key, out _);
                }
            }
        }
    }

    /// <summary>
    /// Räumt die Caches auf der Platte auf: Vorschaubilder, die lange nicht gebraucht wurden (danach die ältesten, bis die Obergrenze
    /// eingehalten ist), abgelaufene Sets, liegengebliebene Temp-Dateien und den nicht mehr genutzten Ordner „thumbs“.
    /// Fehlt später ein Vorschaubild, wird es beim nächsten Gebrauch neu geladen.
    /// </summary>
    /// <param name="ct">Das Abbruch-Token.</param>
    /// <returns>Gelöschte Dateien, freigegebene Bytes und die Größe des Vorschau-Caches danach.</returns>
    internal static (int Files, long Bytes, long Left) CleanCaches(CancellationToken ct)
    {
        int files = 0;
        long bytes = 0;
        var now = DateTime.UtcNow;

        void Remove(FileInfo f)
        {
            try
            {
                var len = f.Length;
                f.Delete();
                files++;
                bytes += len;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // belegt oder schon weg – beim nächsten Mal
            }
        }

        foreach (var dir in new[] { AppliedState.DataDir, CacheDir, SetDir })
        {
            if (Directory.Exists(dir))
            {
                foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*.tmp").Where(f => f.LastWriteTimeUtc < now.AddHours(-1)))
                {
                    Remove(f);
                }
            }
        }

        if (Directory.Exists(SetDir))
        {
            foreach (var f in new DirectoryInfo(SetDir).EnumerateFiles("*.json").Where(f => f.LastWriteTimeUtc < now - SetCacheTime))
            {
                ct.ThrowIfCancellationRequested();
                Remove(f);
            }
        }

        long left = 0;
        if (Directory.Exists(CacheDir))
        {
            var previews = new DirectoryInfo(CacheDir).EnumerateFiles("*.jpg").OrderBy(f => f.LastWriteTimeUtc).ToList();
            left = previews.Sum(f => f.Length);
            foreach (var f in previews)
            {
                ct.ThrowIfCancellationRequested();
                if (f.LastWriteTimeUtc >= now.AddDays(-PreviewKeepDays) && left <= PreviewCacheBytes)
                {
                    break;   // nach Alter sortiert: der Rest ist jünger und passt
                }

                var len = f.Length;
                var before = files;
                Remove(f);
                if (files > before)
                {
                    left -= len;
                }
            }
        }

        // Ordner älterer Versionen, wird nicht mehr benutzt.
        var thumbs = Path.Combine(AppliedState.DataDir, "thumbs");
        if (Directory.Exists(thumbs))
        {
            foreach (var f in new DirectoryInfo(thumbs).EnumerateFiles("*", SearchOption.AllDirectories))
            {
                Remove(f);
            }

            try
            {
                Directory.Delete(thumbs, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // beim nächsten Mal
            }
        }

        return (files, bytes, left);
    }

    /// <summary>
    /// Liest den Aufbau eines Sets aus dem Platten-Cache (höchstens 7 Tage alt).
    /// </summary>
    /// <param name="setId">Die Set-ID.</param>
    /// <returns>Das Set oder <c>null</c>.</returns>
    internal static TpdbSet? CachedSet(string setId)
    {
        if (!IsId(setId))
        {
            return null;
        }

        var path = Path.Combine(SetDir, setId + ".json");
        if (!File.Exists(path) || File.GetLastWriteTimeUtc(path) < DateTime.UtcNow - SetCacheTime)
        {
            return null;
        }

        try
        {
            var set = JsonSerializer.Deserialize<TpdbSet>(File.ReadAllText(path));
            if (set is not null)
            {
                RememberPreviews(set.Posters);
            }

            return set;
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return null;
        }
    }

    /// <summary>
    /// Speichert den Aufbau eines Sets – ohne die sitzungsabhängigen Download- und Herz-Links.
    /// </summary>
    /// <param name="set">Das Set.</param>
    internal static void StoreSet(TpdbSet set)
    {
        if (!IsId(set.Id) || set.Posters.Count == 0)
        {
            return;
        }

        var copy = new TpdbSet
        {
            Id = set.Id,
            Title = set.Title,
            Uploader = set.Uploader,
            Posters = set.Posters.Select(c => new TpdbCard
            {
                PosterId = c.PosterId,
                Type = c.Type,
                Title = c.Title,
                Uploader = c.Uploader,
                SetId = c.SetId,
                SetCount = c.SetCount,
                Preview = c.Preview,
                Page = c.Page,
            }).ToList(),
        };
        Directory.CreateDirectory(SetDir);
        var path = Path.Combine(SetDir, set.Id + ".json");
        var tmp = path + "." + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture) + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(copy));
        File.Move(tmp, path, true);
    }

    /// <summary>
    /// Meldet den Server bei ThePosterDB ab.
    /// </summary>
    internal void Logout() => _session.Forget();

    /// <summary>
    /// Holt den Aufbau eines Sets – aus dem Cache oder von ThePosterDB (dann gespeichert).
    /// </summary>
    /// <param name="setId">Die Set-ID.</param>
    /// <param name="ct">Das Abbruch-Token.</param>
    /// <returns>Das Set.</returns>
    internal async Task<TpdbSet> SetStructureAsync(string setId, CancellationToken ct)
    {
        var set = CachedSet(setId);
        if (set is not null)
        {
            return set;
        }

        set = await _session.SetAsync(setId, false, ct).ConfigureAwait(false);
        StoreSet(set);
        return set;
    }

    /// <summary>
    /// Holt ein öffentliches Vorschaubild (500×750) von images.theposterdb.com und speichert es zwischen.
    /// </summary>
    /// <param name="url">Die Adresse des Vorschaubilds (siehe <see cref="CanonicalPreview"/>).</param>
    /// <param name="ct">Das Abbruch-Token.</param>
    /// <returns>Die Bilddaten oder <c>null</c>.</returns>
    internal Task<byte[]?> PreviewAsync(string url, CancellationToken ct) => PreviewCoreAsync(url, false, ct);

    /// <summary>
    /// Holt ein Vorschaubild für die Bild-Route ohne Anmeldung: aus dem Cache, von ThePosterDB aber nur, wenn das Plugin die Adresse
    /// selbst ausgegeben hat – sonst ließe sich der Cache von außen mit beliebigen Bildern füllen.
    /// </summary>
    /// <param name="url">Die Adresse des Vorschaubilds.</param>
    /// <param name="ct">Das Abbruch-Token.</param>
    /// <returns>Die Bilddaten oder <c>null</c>.</returns>
    internal Task<byte[]?> PublicPreviewAsync(string url, CancellationToken ct) => PreviewCoreAsync(url, true, ct);

    [SuppressMessage("Security", "CA5350:Schwachen Kryptografiealgorithmus nicht verwenden", Justification = "SHA1 dient nur als Dateiname im Vorschau-Cache, nicht der Sicherheit; ein Wechsel würde den vorhandenen Cache verwaisen lassen.")]
    private static byte[] Hash(string canon) => SHA1.HashData(Encoding.UTF8.GetBytes(canon));

    private static long KeyOf(byte[] hash) => BinaryPrimitives.ReadInt64LittleEndian(hash);

    // Ein Treffer im Cache; zuletzt benutzt = Änderungszeit (die Zugriffszeit ist oft abgeschaltet), höchstens einmal am Tag nachgetragen.
    // Eine eben gelöschte oder unlesbare Datei gilt als Fehltreffer (Wettlauf mit dem Aufräumen).
    [SuppressMessage("Security", "CA3003:Code auf Sicherheitsrisiken durch Dateipfadeinschleusung überprüfen", Justification = "Der Dateiname ist ein Hex-Hash der Adresse, der Ordner fest – Pfadteile aus der Anfrage gelangen nicht in den Pfad.")]
    private static async Task<byte[]?> ReadCachedAsync(string path, CancellationToken ct)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var data = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
            var now = DateTime.UtcNow;
            if (File.GetLastWriteTimeUtc(path) < now.AddDays(-1))
            {
                File.SetLastWriteTimeUtc(path, now);
            }

            return data;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    [SuppressMessage("Security", "CA3003:Code auf Sicherheitsrisiken durch Dateipfadeinschleusung überprüfen", Justification = "Der Dateiname ist ein Hex-Hash der Adresse, der Ordner fest – Pfadteile aus der Anfrage gelangen nicht in den Pfad.")]
    private async Task<byte[]?> PreviewCoreAsync(string url, bool onlyKnown, CancellationToken ct)
    {
        // Einheitliche Schreibweise: für alle Adressen von ThePosterDB ist sie gleich der Adresse selbst, der vorhandene Cache bleibt gültig.
        var canon = CanonicalPreview(url);
        if (canon is null)
        {
            return null;
        }

        var hash = Hash(canon);
        var path = Path.Combine(CacheDir, Convert.ToHexStringLower(hash) + ".jpg");
        if (await ReadCachedAsync(path, ct).ConfigureAwait(false) is { } cached)
        {
            return cached;
        }

        if (onlyKnown && !KnownPreviews.ContainsKey(KeyOf(hash)))
        {
            return null;
        }

        await _cdnGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Während des Wartens kann eine gleichzeitige Anfrage es schon geholt haben.
            if (await ReadCachedAsync(path, ct).ConfigureAwait(false) is { } fresh)
            {
                return fresh;
            }

            using var req = new HttpRequestMessage(HttpMethod.Get, canon);
            req.Headers.UserAgent.ParseAdd(UserAgentFor(_logger));
            req.Headers.Accept.ParseAdd("image/avif,image/webp,image/apng,image/svg+xml,image/*,*/*;q=0.8");
            req.Headers.AcceptLanguage.ParseAdd("en-US,en;q=0.9");
            req.Headers.Referrer = new Uri(TpdbSession.Base + "/");
            using var res = await _cdn.SendAsync(req, ct).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode)
            {
                return null;
            }

            var data = await res.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            if (!ImageTools.LooksLikeImage(data))
            {
                return null;
            }

            Directory.CreateDirectory(CacheDir);
            var tmp = path + "." + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture) + ".tmp";
            await File.WriteAllBytesAsync(tmp, data, ct).ConfigureAwait(false);
            File.Move(tmp, path, true);
            return data;
        }
        catch (HttpRequestException ex)
        {
            _logger.PreviewFailed(ex, canon);
            return null;
        }
        finally
        {
            _cdnGate.Release();
        }
    }
}
