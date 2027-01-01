using System.Globalization;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Primitives;

namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Ein Original-Poster von ThePosterDB, wie es der Bildanbieter anbietet: Element, Titelseite (mit Staffel-Filter und Seite) und Poster.
/// </summary>
/// <param name="ItemId">Die ID des Elements, für das das Poster angeboten wird.</param>
/// <param name="TitleId">Die ThePosterDB-Titel-ID.</param>
/// <param name="Season">Der Staffel-Filter der Titelseite (<c>null</c> = Hauptposter).</param>
/// <param name="Page">Die Seite der Titelseite, auf der das Poster steht.</param>
/// <param name="PosterId">Die Poster-ID.</param>
/// <param name="Expires">Der Ablauf des Links in Unix-Sekunden.</param>
/// <param name="Preview">Das Vorschaubild auf dem ThePosterDB-CDN (Parameter <c>v</c>, mitsigniert); <c>null</c> = keins.</param>
internal sealed record ImageLink(Guid ItemId, string TitleId, string? Season, int Page, string PosterId, long Expires, string? Preview = null)
{
    /// <summary>
    /// Holt den Text, über den die Signatur gebildet wird – mit dem Vorschaubild, damit der Link nur genau diese Vorschau holt.
    /// </summary>
    public string Payload => string.Create(CultureInfo.InvariantCulture, $"{ItemId:N}|{TitleId}|{Season}|{Page}|{PosterId}|{Expires}")
                             + (Preview is null ? string.Empty : "|" + Preview);

    /// <summary>
    /// Holt die Abfrage-Parameter des Links (ohne Signatur und Vorschaubild).
    /// </summary>
    public string Query => string.Create(CultureInfo.InvariantCulture, $"i={ItemId:N}&t={TitleId}&s={Season}&p={Page}&id={PosterId}&x={Expires}");

    /// <summary>
    /// Holt einen Wert, der angibt, ob der Link abgelaufen ist.
    /// </summary>
    public bool Expired => DateTimeOffset.UtcNow.ToUnixTimeSeconds() > Expires;

    /// <summary>
    /// Liest einen Link aus seinen Abfrage-Parametern.
    /// </summary>
    /// <param name="query">Die Abfrage-Parameter.</param>
    /// <param name="link">Der Link.</param>
    /// <param name="signature">Die mitgeschickte Signatur.</param>
    /// <returns><c>true</c>, wenn alle Teile gültig sind.</returns>
    public static bool TryParse(IReadOnlyDictionary<string, StringValues> query, out ImageLink? link, out string signature)
    {
        link = null;
        signature = Value(query, "sig");
        var season = Value(query, "s");
        var preview = Value(query, "v");
        if (!Guid.TryParseExact(Value(query, "i"), "N", out var itemId)
            || !TpdbClient.IsId(Value(query, "t"))
            || !TpdbClient.IsId(Value(query, "id"))
            || (season.Length > 0 && !TpdbClient.IsId(season))
            || !int.TryParse(Value(query, "p"), NumberStyles.None, CultureInfo.InvariantCulture, out var page) || page is < 1 or > 50
            || !long.TryParse(Value(query, "x"), NumberStyles.None, CultureInfo.InvariantCulture, out var expires)
            || signature.Length == 0)
        {
            return false;
        }

        link = new ImageLink(itemId, Value(query, "t"), season.Length > 0 ? season : null, page, Value(query, "id"), expires, preview.Length > 0 ? preview : null);
        return true;
    }

    /// <summary>
    /// Liest einen Link aus einer vollständigen Adresse.
    /// </summary>
    /// <param name="url">Die Adresse.</param>
    /// <param name="link">Der Link.</param>
    /// <param name="signature">Die mitgeschickte Signatur.</param>
    /// <returns><c>true</c>, wenn alle Teile gültig sind.</returns>
    public static bool TryParse(string url, out ImageLink? link, out string signature)
    {
        var q = url.IndexOf('?', StringComparison.Ordinal);
        return TryParse(q < 0 ? new Dictionary<string, StringValues>() : QueryHelpers.ParseQuery(url[q..]), out link, out signature);
    }

    private static string Value(IReadOnlyDictionary<string, StringValues> query, string key) =>
        query.TryGetValue(key, out var v) ? v.ToString() : string.Empty;
}
