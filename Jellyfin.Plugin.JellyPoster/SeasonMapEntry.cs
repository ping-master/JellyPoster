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
}
