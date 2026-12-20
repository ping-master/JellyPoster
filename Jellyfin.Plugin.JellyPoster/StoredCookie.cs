namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Ein gespeichertes Cookie der ThePosterDB-Sitzung.
/// </summary>
internal sealed class StoredCookie
{
    /// <summary>
    /// Holt oder setzt den Namen.
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Holt oder setzt den Wert.
    /// </summary>
    public string Value { get; set; } = string.Empty;

    /// <summary>
    /// Holt oder setzt die Domain.
    /// </summary>
    public string Domain { get; set; } = string.Empty;

    /// <summary>
    /// Holt oder setzt den Pfad.
    /// </summary>
    public string Path { get; set; } = "/";

    /// <summary>
    /// Holt oder setzt den Ablauf.
    /// </summary>
    public DateTime Expires { get; set; }

    /// <summary>
    /// Holt oder setzt einen Wert, der angibt, ob das Cookie nur über HTTPS geschickt wird.
    /// </summary>
    public bool Secure { get; set; }

    /// <summary>
    /// Holt oder setzt einen Wert, der angibt, ob das Cookie für Skripte unsichtbar ist.
    /// </summary>
    public bool HttpOnly { get; set; }
}
