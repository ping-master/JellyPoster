namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Die Art eines Elements in einer Poster-Gruppe – bestimmt seine (übersetzte) Bezeichnung.
/// </summary>
internal enum MemberRole
{
    /// <summary>
    /// Ein Teil einer Sammlung (Film oder Serie) mit eigenem Namen.
    /// </summary>
    Part,

    /// <summary>
    /// Das Poster einer Serie.
    /// </summary>
    SeriesPoster,

    /// <summary>
    /// Eine Staffel (auch Specials).
    /// </summary>
    Season,

    /// <summary>
    /// Das Poster eines Films.
    /// </summary>
    MoviePoster,

    /// <summary>
    /// Das Poster einer Sammlung.
    /// </summary>
    CollectionPoster,
}
