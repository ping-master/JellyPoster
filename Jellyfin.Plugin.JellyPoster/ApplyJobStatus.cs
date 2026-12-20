namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Momentaufnahme eines Hintergrundauftrags für die Oberfläche.
/// </summary>
/// <param name="Id">Die Auftrags-ID.</param>
/// <param name="Kind">Die Art: „reihe“ oder „set“.</param>
/// <param name="Title">Der Titel für die Anzeige.</param>
/// <param name="Context">Die Ansicht, aus der er gestartet wurde (von der Oberfläche vergeben, z. B. „set:100848“).</param>
/// <param name="SetId">Das Set, das danach gemerkt wird; <c>null</c> = keins.</param>
/// <param name="State">Der Zustand: „queued“, „running“, „done“ oder „cancelled“ (Server-Ende).</param>
/// <param name="Done">Die Zahl der fertigen Titel.</param>
/// <param name="Total">Die Zahl aller Titel.</param>
/// <param name="Current">Der Titel, der gerade gesetzt wird.</param>
/// <param name="Ok">Die Zahl der gesetzten Poster.</param>
/// <param name="Errors">Die Poster, die nicht gesetzt werden konnten.</param>
/// <param name="Remembered">Ein Wert, der angibt, ob das Set durch diesen Auftrag neu gemerkt wurde.</param>
/// <param name="Created">Der Zeitpunkt des Anlegens (UTC).</param>
/// <param name="Finished">Der Zeitpunkt des Endes (UTC); <c>null</c> = läuft noch.</param>
public sealed record ApplyJobStatus(
    string Id,
    string Kind,
    string Title,
    string? Context,
    string? SetId,
    string State,
    int Done,
    int Total,
    string? Current,
    int Ok,
    IReadOnlyList<ApplyError> Errors,
    bool Remembered,
    DateTime Created,
    DateTime? Finished);
