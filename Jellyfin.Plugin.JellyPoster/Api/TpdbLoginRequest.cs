namespace Jellyfin.Plugin.JellyPoster.Api;

/// <summary>
/// Anmeldedaten für ThePosterDB; das Passwort wird nur für die Anmeldung verwendet und nie gespeichert.
/// </summary>
public sealed class TpdbLoginRequest
{
    /// <summary>
    /// Holt oder setzt den Benutzernamen oder die E-Mail-Adresse.
    /// </summary>
    public string Login { get; set; } = string.Empty;

    /// <summary>
    /// Holt oder setzt das Passwort.
    /// </summary>
    public string Password { get; set; } = string.Empty;
}
