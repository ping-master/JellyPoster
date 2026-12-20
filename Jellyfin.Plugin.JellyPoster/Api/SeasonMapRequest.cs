namespace Jellyfin.Plugin.JellyPoster.Api;

/// <summary>
/// Anfrage, die Staffel-Zuordnung einer Serie zu speichern (leere Zuordnung löscht sie, dann gilt wieder die gleiche Zählung).
/// </summary>
public sealed class SeasonMapRequest
{
    /// <summary>
    /// Holt oder setzt die ID der Serie.
    /// </summary>
    public Guid ItemId { get; set; }

    /// <summary>
    /// Holt oder setzt die ThePosterDB-Titel-ID, für die die Zuordnung gilt.
    /// </summary>
    public string TitleId { get; set; } = string.Empty;

    /// <summary>
    /// Holt die Zuordnung Jellyfin-Staffel → ThePosterDB-Staffel.
    /// </summary>
    public IReadOnlyDictionary<int, int>? Map { get; init; }
}
