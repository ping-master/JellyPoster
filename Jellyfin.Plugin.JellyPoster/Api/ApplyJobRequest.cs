namespace Jellyfin.Plugin.JellyPoster.Api;

/// <summary>
/// Anfrage, mehrere Titel im Hintergrund mit Postern aus Sets zu versorgen (Reihe, Set für die ganze Bibliothek).
/// </summary>
public sealed class ApplyJobRequest
{
    /// <summary>
    /// Holt oder setzt die Art: „reihe“ oder „set“.
    /// </summary>
    public string Kind { get; set; } = "set";

    /// <summary>
    /// Holt oder setzt den Titel für die Anzeige.
    /// </summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>
    /// Holt oder setzt die Ansicht, aus der er gestartet wurde (frei wählbar, wird zurückgegeben).
    /// </summary>
    public string? Context { get; set; }

    /// <summary>
    /// Holt oder setzt das Set, das danach gemerkt wird, wenn etwas gesetzt wurde; <c>null</c> = keins.
    /// </summary>
    public string? RememberSetId { get; set; }

    /// <summary>
    /// Holt die Titel.
    /// </summary>
    public IReadOnlyList<ApplyJobStepRequest> Steps { get; init; } = [];
}
