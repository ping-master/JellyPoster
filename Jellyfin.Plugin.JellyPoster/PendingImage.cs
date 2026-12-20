namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Ein Original, das Jellyfin eben über den Bildanbieter geladen hat und gleich als Poster speichern wird.
/// </summary>
/// <param name="Card">Die Posterkarte (Ersteller, Set, Titel).</param>
/// <param name="At">Der Zeitpunkt des Ladens.</param>
internal sealed record PendingImage(TpdbCard Card, DateTime At);
