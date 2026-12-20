namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Ein ThePosterDB-Set mit allen Postern.
/// </summary>
internal sealed class TpdbSet
{
    /// <summary>
    /// Holt oder setzt die Set-ID.
    /// </summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>
    /// Holt oder setzt den Titel des Sets.
    /// </summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>
    /// Holt oder setzt den Ersteller des Sets.
    /// </summary>
    public string? Uploader { get; set; }

    /// <summary>
    /// Holt oder setzt die Posterkarten des Sets.
    /// </summary>
    public List<TpdbCard> Posters { get; set; } = [];
}
