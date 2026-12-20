namespace Jellyfin.Plugin.JellyPoster.Api;

/// <summary>
/// Anfrage, ausgewählte Poster eines Sets auf die Elemente einer Serie, einer Sammlung oder eines Films zu setzen.
/// </summary>
public sealed class TpdbApplyRequest
{
    /// <summary>
    /// Holt oder setzt die ThePosterDB-Set-ID.
    /// </summary>
    public string SetId { get; set; } = string.Empty;

    /// <summary>
    /// Holt oder setzt die ID des Hauptelements (Serie, Sammlung oder Film).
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
    /// Holt oder setzt einen Wert, der angibt, ob das Set danach gemerkt wird, wenn es auch andere Titel hat (Set-Ansicht:
    /// „Alle anwenden“, „Ausgewählte anwenden“).
    /// </summary>
    public bool Remember { get; set; }
}
