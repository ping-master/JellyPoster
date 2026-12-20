namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Gespeicherte ThePosterDB-Sitzung (nur Cookies, nie das Passwort).
/// </summary>
internal sealed class StoredSession
{
    /// <summary>
    /// Holt oder setzt den angemeldeten Kontonamen.
    /// </summary>
    public string? Account { get; set; }

    /// <summary>
    /// Holt oder setzt die Cookies der Sitzung.
    /// </summary>
    public List<StoredCookie> Cookies { get; set; } = [];
}
