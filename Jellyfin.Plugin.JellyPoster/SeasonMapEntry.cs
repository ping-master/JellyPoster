namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Staffel-Zuordnung einer Serie, wenn ThePosterDB anders zählt als die Bibliothek (z. B. dort 5 Teile, hier 3 Staffeln).
/// </summary>
internal sealed class SeasonMapEntry
{
    /// <summary>
    /// Holt oder setzt die ThePosterDB-Titel-ID, für die die Zuordnung gilt.
    /// </summary>
    public string TitleId { get; set; } = string.Empty;

    /// <summary>
    /// Holt oder setzt die Zuordnung Staffel in Jellyfin → Staffel auf ThePosterDB (fehlt = kein Poster).
    /// </summary>
    public Dictionary<int, int> Map { get; set; } = [];

    /// <summary>
    /// Holt oder setzt die Staffeln, die es beim Speichern gab. So lässt sich „kein Poster gewählt“ von „Staffel kam erst später dazu“
    /// unterscheiden; <c>null</c> = vor 1.4.4.0 gespeichert.
    /// </summary>
    public List<int>? Known { get; set; }
}
