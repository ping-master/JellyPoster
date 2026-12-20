namespace Jellyfin.Plugin.JellyPoster.Api;

/// <summary>
/// Anfrage, ein einzelnes Poster einer Titelseite (Sortierung nach Likes, ggf. Staffel-Filter) auf ein Element zu setzen.
/// </summary>
public sealed class TpdbSingleRequest
{
    /// <summary>
    /// Holt oder setzt die ThePosterDB-Titel-ID.
    /// </summary>
    public string TitleId { get; set; } = string.Empty;

    /// <summary>
    /// Holt oder setzt den Staffel-Filter: <c>null</c> = Serien-, Film- oder Sammlungsposter, „0“ = Specials, „1“ … = Staffel.
    /// </summary>
    public string? Season { get; set; }

    /// <summary>
    /// Holt oder setzt die Seitennummer.
    /// </summary>
    public int Page { get; set; } = 1;

    /// <summary>
    /// Holt oder setzt die Poster-ID.
    /// </summary>
    public string PosterId { get; set; } = string.Empty;

    /// <summary>
    /// Holt oder setzt die ID des Elements, das das Poster bekommt.
    /// </summary>
    public Guid TargetId { get; set; }

    /// <summary>
    /// Holt oder setzt den Sprachfilter der Titelseite (<c>null</c> = ohne).
    /// </summary>
    public string? Language { get; set; }
}
