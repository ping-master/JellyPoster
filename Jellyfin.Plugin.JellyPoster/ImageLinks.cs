using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using MediaBrowser.Controller;

namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Signierte interne Links auf ThePosterDB-Originale für den Bildanbieter. Jellyfin lädt ein im Dialog „Bilder bearbeiten“
/// gewähltes Bild selbst per HTTP (ohne die Anmeldung des Plugins); der Link zeigt deshalb auf einen Endpunkt des Plugins,
/// der das Original über die Server-Sitzung holt. Die Signatur (HMAC-SHA256 mit einem zufälligen Schlüssel des Servers)
/// verhindert, dass jemand über den anonymen Endpunkt beliebige Poster mit der Anmeldung lädt. Links gibt es nur für Admins
/// (siehe <see cref="TpdbImageProvider"/>); sie gelten eine Stunde.
/// </summary>
public sealed class ImageLinks
{
    private const int MaxViews = 4;
    private const long MaxViewBytes = 64L * 1024 * 1024;
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);
    private static readonly TimeSpan PendingWindow = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan ViewTime = TimeSpan.FromMinutes(10);
    private readonly IServerApplicationHost _host;
    private readonly TpdbClient _tpdb;
    private readonly Lazy<byte[]> _key = new(LoadKey);
    private readonly ConcurrentDictionary<Guid, PendingImage> _pending = new();

    // Originale für „In neuem Tab öffnen“ (ohne Anmeldung): einige Minuten im Speicher, laufende Abrufe werden geteilt.
    private readonly object _viewLock = new();
    private readonly Dictionary<string, (DateTime At, byte[] Data)> _views = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Task<byte[]>> _viewsLoading = new(StringComparer.Ordinal);

    /// <summary>
    /// Initialisiert eine neue Instanz der <see cref="ImageLinks"/> Klasse.
    /// </summary>
    /// <param name="host">Der Server (für die lokale Adresse).</param>
    /// <param name="tpdb">Der ThePosterDB-Zugang.</param>
    public ImageLinks(IServerApplicationHost host, TpdbClient tpdb)
    {
        _host = host;
        _tpdb = tpdb;
    }

    private static string KeyFile => Path.Combine(AppliedState.DataDir, "bildlink-schluessel.bin");

    /// <summary>
    /// Baut den signierten Link auf ein Original.
    /// </summary>
    /// <param name="itemId">Die ID des Elements.</param>
    /// <param name="titleId">Die ThePosterDB-Titel-ID.</param>
    /// <param name="season">Der Staffel-Filter der Titelseite.</param>
    /// <param name="page">Die Seite der Titelseite.</param>
    /// <param name="posterId">Die Poster-ID.</param>
    /// <param name="preview">Das Vorschaubild auf dem ThePosterDB-CDN.</param>
    /// <returns>Die Adresse relativ zum Server (mit dessen Basis-Pfad).</returns>
    /// <remarks>
    /// Relativ, weil Jellyfins Dialog „Bilder bearbeiten“ die Adresse im Browser als Vorschau lädt – der kennt nur die Adresse, über
    /// die er den Server erreicht. Für Bildabrufe des Browsers liefert der Link nur die Vorschau (<c>v</c>), das Original kommt erst
    /// beim Übernehmen, das <see cref="Api.RemoteImageDownloadFilter"/> im Server erledigt.
    /// </remarks>
    internal string Url(Guid itemId, string titleId, string? season, int page, string posterId, string preview)
    {
        var link = new ImageLink(itemId, titleId, season, page, posterId, DateTimeOffset.UtcNow.Add(Lifetime).ToUnixTimeSeconds(), preview);
        var basePath = new Uri(_host.GetApiUrlForLocalAccess(null, false)).AbsolutePath.TrimEnd('/');
        return $"{basePath}/JellyPoster/Bild/Original?{link.Query}&sig={Sign(link)}&v={Uri.EscapeDataString(preview)}";
    }

    /// <summary>
    /// Prüft Signatur und Ablauf eines Links.
    /// </summary>
    /// <param name="link">Der Link.</param>
    /// <param name="signature">Die mitgeschickte Signatur.</param>
    /// <returns><c>true</c>, wenn der Link echt und nicht abgelaufen ist.</returns>
    internal bool Verify(ImageLink link, string signature)
    {
        var want = Encoding.ASCII.GetBytes(Sign(link));
        var got = Encoding.ASCII.GetBytes(signature);
        return !link.Expired && CryptographicOperations.FixedTimeEquals(want, got);
    }

    /// <summary>
    /// Lädt das Original über die Server-Sitzung und merkt es für die Übernahme der Herkunft vor.
    /// </summary>
    /// <param name="link">Der (geprüfte) Link.</param>
    /// <param name="ct">Das Abbruch-Token.</param>
    /// <returns>Die Bilddaten.</returns>
    internal Task<byte[]> DownloadAsync(ImageLink link, CancellationToken ct) => DownloadAsync(link, link.ItemId, ct);

    /// <summary>
    /// Lädt das Original über die Server-Sitzung und merkt es für das genannte Element vor (Übernahme der Herkunft).
    /// </summary>
    /// <param name="link">Der geprüfte Link.</param>
    /// <param name="forItem">Das Element, das das Bild bekommt.</param>
    /// <param name="ct">Das Abbruch-Token.</param>
    /// <returns>Die Bilddaten.</returns>
    internal async Task<byte[]> DownloadAsync(ImageLink link, Guid forItem, CancellationToken ct)
    {
        var url = TpdbSession.TitleUrl(link.TitleId, link.Page, link.Season, "Likes");
        var (data, card) = await _tpdb.Session.DownloadPosterAsync(url, link.PosterId, ct).ConfigureAwait(false);
        _pending[forItem] = new PendingImage(card, DateTime.UtcNow);
        return data;
    }

    /// <summary>
    /// Liefert das Original für die Anzeige ohne Anmeldung („In neuem Tab öffnen“): ohne Vormerken der Herkunft (gewählt ist damit
    /// nichts) und einige Minuten im Speicher, damit wiederholte Aufrufe eines Links ThePosterDB nicht jedes Mal erneut fragen.
    /// </summary>
    /// <param name="link">Der geprüfte Link.</param>
    /// <param name="ct">Das Abbruch-Token.</param>
    /// <returns>Die Bilddaten.</returns>
    internal async Task<byte[]> ViewAsync(ImageLink link, CancellationToken ct)
    {
        var key = string.Create(CultureInfo.InvariantCulture, $"{link.TitleId}|{link.Season}|{link.Page}|{link.PosterId}");
        Task<byte[]>? task;
        lock (_viewLock)
        {
            TrimViews();
            if (_views.TryGetValue(key, out var hit))
            {
                return hit.Data;
            }

            if (!_viewsLoading.TryGetValue(key, out task))
            {
                task = LoadViewAsync(key, link);
                _viewsLoading[key] = task;
            }
        }

        return await task.WaitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Holt und entfernt das vorgemerkte Original eines Elements, wenn es eben (vor höchstens 2 Minuten) geladen wurde.
    /// </summary>
    /// <param name="itemId">Die Element-ID.</param>
    /// <returns>Das vorgemerkte Original oder <c>null</c>.</returns>
    internal PendingImage? TakePending(Guid itemId)
    {
        foreach (var old in _pending.Where(kv => DateTime.UtcNow - kv.Value.At > PendingWindow).Select(kv => kv.Key).ToList())
        {
            _pending.TryRemove(old, out _);
        }

        return _pending.TryRemove(itemId, out var p) ? p : null;
    }

    // Zufälliger Schlüssel des Servers, einmal erzeugt; Datei nur für den Jellyfin-Benutzer lesbar (gleich so angelegt).
    private static byte[] LoadKey()
    {
        if (File.Exists(KeyFile))
        {
            var k = File.ReadAllBytes(KeyFile);
            if (k.Length == 32)
            {
                return k;
            }
        }

        var key = RandomNumberGenerator.GetBytes(32);
        StateFile.WritePrivate(KeyFile, key);
        return key;
    }

    private async Task<byte[]> LoadViewAsync(string key, ImageLink link)
    {
        await Task.Yield();   // erst eintragen lassen, dann laden
        try
        {
            // Nicht an die Anfrage gebunden: Der Abruf wird geteilt, die Grenzen der Sitzung (Zeit, Größe) gelten trotzdem.
            var url = TpdbSession.TitleUrl(link.TitleId, link.Page, link.Season, "Likes");
            var (data, _) = await _tpdb.Session.DownloadPosterAsync(url, link.PosterId, CancellationToken.None).ConfigureAwait(false);
            lock (_viewLock)
            {
                _views[key] = (DateTime.UtcNow, data);
                TrimViews();
            }

            return data;
        }
        finally
        {
            lock (_viewLock)
            {
                _viewsLoading.Remove(key);
            }
        }
    }

    // Abgelaufene entfernen, dann die ältesten, bis Anzahl und Größe passen (nur unter _viewLock aufrufen).
    private void TrimViews()
    {
        var now = DateTime.UtcNow;
        foreach (var old in _views.Where(kv => now - kv.Value.At > ViewTime).Select(kv => kv.Key).ToList())
        {
            _views.Remove(old);
        }

        while (_views.Count > MaxViews || (_views.Count > 1 && _views.Values.Sum(v => (long)v.Data.Length) > MaxViewBytes))
        {
            _views.Remove(_views.MinBy(kv => kv.Value.At).Key);
        }
    }

    private string Sign(ImageLink link) => Convert.ToHexStringLower(HMACSHA256.HashData(_key.Value, Encoding.UTF8.GetBytes(link.Payload)));
}
