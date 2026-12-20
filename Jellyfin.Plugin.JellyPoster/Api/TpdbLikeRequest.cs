namespace Jellyfin.Plugin.JellyPoster.Api;

/// <summary>
/// Anfrage, ein Poster auf ThePosterDB zu liken oder das Like zurückzunehmen.
/// </summary>
public sealed class TpdbLikeRequest
{
    /// <summary>
    /// Holt oder setzt die Poster-ID.
    /// </summary>
    public string PosterId { get; set; } = string.Empty;

    /// <summary>
    /// Holt oder setzt die Set-ID, auf deren Seite das Poster steht.
    /// </summary>
    public string? SetId { get; set; }

    /// <summary>
    /// Holt oder setzt die Titel-ID, auf deren Seite das Poster steht.
    /// </summary>
    public string? TitleId { get; set; }

    /// <summary>
    /// Holt oder setzt den Staffel-Filter der Titelseite.
    /// </summary>
    public string? Season { get; set; }

    /// <summary>
    /// Holt oder setzt die Seitennummer.
    /// </summary>
    public int Page { get; set; } = 1;

    /// <summary>
    /// Holt oder setzt den Sprachfilter der Titelseite (<c>null</c> = ohne).
    /// </summary>
    public string? Language { get; set; }
}
