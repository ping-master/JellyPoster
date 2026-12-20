namespace Jellyfin.Plugin.JellyPoster.Api;

/// <summary>
/// Anfrage, ein Set für die Automatik zu merken oder zu vergessen.
/// </summary>
public sealed class RememberSetRequest
{
    /// <summary>
    /// Holt oder setzt die ThePosterDB-Set-ID.
    /// </summary>
    public string SetId { get; set; } = string.Empty;

    /// <summary>
    /// Holt oder setzt einen Wert, der angibt, ob das Set gemerkt (<c>true</c>) oder vergessen wird.
    /// </summary>
    public bool Remember { get; set; } = true;
}
