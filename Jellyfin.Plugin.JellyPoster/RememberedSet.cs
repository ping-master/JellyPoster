namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Ein gemerktes Set: neue Titel der Bibliothek, für die es Poster hat, bekommen sie automatisch.
/// </summary>
internal sealed class RememberedSet
{
    /// <summary>
    /// Holt oder setzt den Titel des Sets.
    /// </summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>
    /// Holt oder setzt den Ersteller des Sets.
    /// </summary>
    public string? Uploader { get; set; }

    /// <summary>
    /// Holt oder setzt, seit wann das Set gemerkt ist – als „neu“ gelten Titel, die danach in die Bibliothek kamen.
    /// </summary>
    public DateTime Since { get; set; }

    /// <summary>
    /// Holt oder setzt den Zeitpunkt der letzten Prüfung durch die Automatik.
    /// </summary>
    public DateTime? LastRun { get; set; }

    /// <summary>
    /// Holt oder setzt, wie viele Poster die Automatik daraus schon gesetzt hat.
    /// </summary>
    public int AutoApplied { get; set; }
}
