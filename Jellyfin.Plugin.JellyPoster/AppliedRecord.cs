using System.Text.RegularExpressions;
using MediaBrowser.Controller.Entities;

namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Herkunft eines gesetzten Posters: aus welchem Set, von wem, wann – und welches Bild Jellyfin danach hatte.
/// </summary>
internal sealed class AppliedRecord
{
    /// <summary>
    /// Holt oder setzt die Pack-ID („tpdb:&lt;Set-ID&gt;“ oder die ID eines Import-Plans).
    /// </summary>
    public string PackId { get; set; } = string.Empty;

    /// <summary>
    /// Holt oder setzt den Anzeigenamen des Sets („Name – Ersteller [Variante n]“).
    /// </summary>
    public string PackName { get; set; } = string.Empty;

    /// <summary>
    /// Holt oder setzt den Titel bzw. Dateinamen des Posters im Set.
    /// </summary>
    public string File { get; set; } = string.Empty;

    /// <summary>
    /// Holt oder setzt den Zeitpunkt, zu dem das Poster gesetzt wurde.
    /// </summary>
    public DateTime At { get; set; }

    /// <summary>
    /// Holt oder setzt den Ersteller des Sets (ThePosterDB-Uploader) – er bestimmt den Stil, den neue Staffeln bekommen sollen.
    /// </summary>
    public string? Creator { get; set; }

    /// <summary>
    /// Holt oder setzt die Herkunft: <c>null</c> = Plugin, „Skript“ = aus einem früheren Import übernommen.
    /// </summary>
    public string? Source { get; set; }

    /// <summary>
    /// Holt oder setzt den Pfad des Posters, wie Jellyfin es nach dem Setzen gespeichert hat (Fingerabdruck).
    /// </summary>
    public string? ImagePath { get; set; }

    /// <summary>
    /// Holt oder setzt den Änderungszeitpunkt des Posters nach dem Setzen (Fingerabdruck).
    /// </summary>
    public DateTime? ImageDate { get; set; }

    /// <summary>
    /// Holt einen Wert, der angibt, ob der Fingerabdruck des gesetzten Bildes bekannt ist.
    /// </summary>
    public bool HasFingerprint => ImagePath is not null && ImageDate is not null;

    /// <summary>
    /// Bestimmt den Ersteller, notfalls aus dem Anzeigenamen „Name – Ersteller [Variante n]“.
    /// </summary>
    /// <returns>Der Ersteller oder <c>null</c>.</returns>
    public string? CreatorName()
    {
        if (!string.IsNullOrWhiteSpace(Creator))
        {
            return Creator;
        }

        var i = PackName.LastIndexOf(" – ", StringComparison.Ordinal);
        if (i < 0)
        {
            return null;
        }

        var c = Regex.Replace(PackName[(i + 3)..], @"\s*\[Variante \d+\]$", string.Empty).Trim();
        return c.Length == 0 ? null : c;
    }

    /// <summary>
    /// Prüft, ob das Element noch das gesetzte Poster hat: gleicher Pfad und gleicher Änderungszeitpunkt (±2 s).
    /// Jellyfin schreibt ein ersetztes Poster (von Hand oder durch eine Aktualisierung) neu, dann ändert sich der Zeitpunkt.
    /// </summary>
    /// <param name="info">Das aktuelle Poster des Elements.</param>
    /// <returns><c>true</c> = unverändert, <c>false</c> = ersetzt, <c>null</c> = kein Fingerabdruck bekannt.</returns>
    public bool? StillApplied(ItemImageInfo? info)
    {
        if (!HasFingerprint)
        {
            return null;
        }

        return info is not null
            && string.Equals(info.Path, ImagePath, StringComparison.Ordinal)
            && Math.Abs((info.DateModified - ImageDate!.Value).TotalSeconds) < 2;
    }
}
