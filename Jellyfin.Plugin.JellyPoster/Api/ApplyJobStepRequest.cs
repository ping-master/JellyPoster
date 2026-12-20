namespace Jellyfin.Plugin.JellyPoster.Api;

/// <summary>
/// Ein Titel in einem Hintergrundauftrag.
/// </summary>
public sealed class ApplyJobStepRequest
{
    /// <summary>
    /// Holt oder setzt die ThePosterDB-Set-ID.
    /// </summary>
    public string SetId { get; set; } = string.Empty;

    /// <summary>
    /// Holt oder setzt die ID des Titels (Serie, Sammlung oder Film).
    /// </summary>
    public Guid ItemId { get; set; }

    /// <summary>
    /// Holt oder setzt die ThePosterDB-Titel-ID für die Staffel-Prüfung.
    /// </summary>
    public string? TitleId { get; set; }

    /// <summary>
    /// Holt die IDs der Poster, die gesetzt werden.
    /// </summary>
    public IReadOnlyList<string> PosterIds { get; init; } = [];

    /// <summary>
    /// Holt oder setzt den Namen für Fortschritt und Fehler.
    /// </summary>
    public string Label { get; set; } = string.Empty;
}
