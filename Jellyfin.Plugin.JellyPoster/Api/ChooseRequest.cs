namespace Jellyfin.Plugin.JellyPoster.Api;

/// <summary>
/// Anfrage, für ein Element einen bestimmten ThePosterDB-Titel festzulegen.
/// </summary>
public sealed class ChooseRequest
{
    /// <summary>
    /// Holt oder setzt die ID des Elements.
    /// </summary>
    public Guid ItemId { get; set; }

    /// <summary>
    /// Holt oder setzt die ThePosterDB-Titel-ID; <c>null</c> oder leer hebt die Wahl auf.
    /// </summary>
    public string? TitleId { get; set; }
}
