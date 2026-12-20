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
/// verhindert, dass jemand über den anonymen Endpunkt beliebige Poster mit der Anmeldung lädt.
/// </summary>
public sealed class ImageLinks
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(6);
    private static readonly TimeSpan PendingWindow = TimeSpan.FromMinutes(2);
    private readonly IServerApplicationHost _host;
    private readonly TpdbClient _tpdb;
    private readonly Lazy<byte[]> _key = new(LoadKey);
    private readonly ConcurrentDictionary<Guid, PendingImage> _pending = new();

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
        var link = new ImageLink(itemId, titleId, season, page, posterId, DateTimeOffset.UtcNow.Add(Lifetime).ToUnixTimeSeconds());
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

    // Zufälliger Schlüssel des Servers, einmal erzeugt; Datei nur für den Jellyfin-Benutzer lesbar.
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
        Directory.CreateDirectory(AppliedState.DataDir);
        var tmp = KeyFile + "." + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture) + ".tmp";
        File.WriteAllBytes(tmp, key);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        File.Move(tmp, KeyFile, true);
        return key;
    }

    private string Sign(ImageLink link) => Convert.ToHexStringLower(HMACSHA256.HashData(_key.Value, Encoding.UTF8.GetBytes(link.Payload)));
}
