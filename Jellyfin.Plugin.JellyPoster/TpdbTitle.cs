namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Ein Titel (Film, Serie oder Sammlung) aus der ThePosterDB-Suche.
/// </summary>
/// <param name="Id">Die ThePosterDB-Titel-ID.</param>
/// <param name="Name">Der Name des Titels.</param>
/// <param name="Year">Das Jahr als Text (leer, wenn unbekannt).</param>
internal sealed record TpdbTitle(string Id, string Name, string Year);
