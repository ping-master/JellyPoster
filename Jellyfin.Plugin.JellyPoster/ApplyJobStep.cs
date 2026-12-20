namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Ein Titel in einem Hintergrundauftrag: welche Poster aus welchem Set auf ihn kommen.
/// </summary>
/// <param name="ItemId">Die ID des Titels (Serie, Film oder Sammlung).</param>
/// <param name="SetId">Die Set-ID.</param>
/// <param name="TitleId">Die ThePosterDB-Titel-ID; <c>null</c> = ohne.</param>
/// <param name="PosterIds">Die zu setzenden Poster-IDs.</param>
/// <param name="Label">Der Name für Fortschritt und Fehler.</param>
public sealed record ApplyJobStep(Guid ItemId, string SetId, string? TitleId, IReadOnlyList<string> PosterIds, string Label);
