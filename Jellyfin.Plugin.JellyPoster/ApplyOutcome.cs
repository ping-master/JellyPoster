namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Ergebnis beim Setzen der Poster eines Titels aus einem Set.
/// </summary>
/// <param name="Ok">Die Zahl der gesetzten Poster.</param>
/// <param name="Errors">Die Poster, die nicht gesetzt werden konnten.</param>
/// <param name="Throttled">Ein Wert, der angibt, ob ThePosterDB auch nach den Wartezeiten noch bremst (HTTP 429) – dann aufhören.</param>
/// <param name="OtherTitles">Ein Wert, der angibt, ob das Set auch Poster für andere Titel hat (Filme, Serien, Sammlungen außerhalb dieses Titels).</param>
public sealed record ApplyOutcome(int Ok, IReadOnlyList<ApplyError> Errors, bool Throttled, bool OtherTitles);
