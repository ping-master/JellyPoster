using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Einstellungen des Plugins.
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>
    /// Holt oder setzt zusätzliche Aliase „Name auf ThePosterDB = Name in Jellyfin“, einer pro Zeile (ergänzen bzw. überschreiben die eingebauten).
    /// </summary>
    public string Aliases { get; set; } = string.Empty;

    /// <summary>
    /// Holt oder setzt die Kennung gegenüber ThePosterDB (leer = aktueller Chrome).
    /// </summary>
    public string UserAgent { get; set; } = string.Empty;

    /// <summary>
    /// Holt oder setzt die bevorzugten Ersteller (Komma-getrennt) – ihre Sets werden hervorgehoben.
    /// </summary>
    public string PreferredCreators { get; set; } = string.Empty;

    /// <summary>
    /// Holt oder setzt einen Wert, der angibt, ob neue Staffeln (und Filme einer Sammlung) das Poster vom selben Ersteller bekommen.
    /// </summary>
    public bool AutoNewSeasons { get; set; } = true;

    /// <summary>
    /// Holt oder setzt einen Wert, der angibt, ob auch ältere Lücken (Staffeln oder Filme ohne Set-Poster) geschlossen werden, wenn der Ersteller sie inzwischen anbietet.
    /// </summary>
    public bool AutoFillGaps { get; set; } = true;

    /// <summary>
    /// Holt oder setzt einen Wert, der angibt, ob der Bildanbieter „ThePosterDB“ auch bei automatischen Bild-Aktualisierungen lädt
    /// (nur in Bibliotheken, in denen er als Bildquelle eingeschaltet ist). Aus: nur Auswahl im Dialog „Bilder bearbeiten“.
    /// </summary>
    public bool ProviderInAutoRefresh { get; set; }

    /// <summary>
    /// Holt oder setzt die bevorzugte Sprache auf ThePosterDB: leer = keine, „txt“ = textlos, sonst ein Sprachkürzel wie „de“.
    /// Sets und Poster in dieser Sprache stehen in der Oberfläche oben und sind markiert.
    /// </summary>
    public string TpdbLanguage { get; set; } = string.Empty;
}
