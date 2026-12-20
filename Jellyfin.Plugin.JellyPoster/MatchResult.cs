using MediaBrowser.Controller.Entities;

namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Ergebnis der Zuordnung eines Poster-Titels („Name (Jahr) - Season n“) zur Bibliothek.
/// </summary>
internal sealed class MatchResult
{
    /// <summary>
    /// Holt oder setzt die Art: Movie, Series, Season, BoxSet oder <c>null</c> (nicht zugeordnet).
    /// </summary>
    public string? Kind { get; set; }

    /// <summary>
    /// Holt oder setzt das Element, das das Poster bekäme.
    /// </summary>
    public BaseItem? Target { get; set; }

    /// <summary>
    /// Holt oder setzt den Film, die Serie oder die Sammlung, unter der das Poster gruppiert wird.
    /// </summary>
    public BaseItem? Group { get; set; }

    /// <summary>
    /// Holt oder setzt die Staffelnummer aus dem Titel.
    /// </summary>
    public int? SeasonNumber { get; set; }

    /// <summary>
    /// Holt oder setzt den Namen aus dem Titel.
    /// </summary>
    public string? ParsedTitle { get; set; }

    /// <summary>
    /// Holt oder setzt das Jahr aus dem Titel.
    /// </summary>
    public int? ParsedYear { get; set; }

    /// <summary>
    /// Holt oder setzt einen Wert, der angibt, ob der Titel gefunden wurde, das Jahr aber abweicht (<see cref="Group"/> ist dann ein Vorschlag).
    /// </summary>
    public bool YearMismatch { get; set; }

    /// <summary>
    /// Holt oder setzt, warum nicht zugeordnet wurde (für die Anzeige).
    /// </summary>
    public string? Reason { get; set; }
}
