namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Ein Poster, das nicht gesetzt werden konnte.
/// </summary>
/// <param name="Label">Das Element („Staffel 2“, „Filmposter“ …), bei Aufträgen mit dem Titel davor.</param>
/// <param name="Message">Die Ursache.</param>
public sealed record ApplyError(string Label, string Message);
