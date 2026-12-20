namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Eine Posterkarte auf einer Set- oder Titelseite von ThePosterDB.
/// </summary>
internal sealed class TpdbCard
{
    /// <summary>
    /// Holt oder setzt die Poster-ID.
    /// </summary>
    public string PosterId { get; set; } = string.Empty;

    /// <summary>
    /// Holt oder setzt die Art (show, season, movie, collection).
    /// </summary>
    public string Type { get; set; } = string.Empty;

    /// <summary>
    /// Holt oder setzt den Titel im Dateinamen-Schema, z. B. „Breaking Bad (2008) - Season 1“.
    /// </summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>
    /// Holt oder setzt den Ersteller.
    /// </summary>
    public string? Uploader { get; set; }

    /// <summary>
    /// Holt oder setzt die ID des Sets, zu dem das Poster gehört.
    /// </summary>
    public string? SetId { get; set; }

    /// <summary>
    /// Holt oder setzt die Zahl der Poster im Set.
    /// </summary>
    public int SetCount { get; set; }

    /// <summary>
    /// Holt oder setzt die Adresse des öffentlichen Vorschaubilds.
    /// </summary>
    public string? Preview { get; set; }

    /// <summary>
    /// Holt oder setzt den Download-Link (nur angemeldet).
    /// </summary>
    public string? DownloadHref { get; set; }

    /// <summary>
    /// Holt oder setzt den Dateinamen des Downloads (nur angemeldet), z. B. „Breaking Bad (2008) - Season 1.jpg“ – so heißt das Bild auch im ZIP des Sets.
    /// </summary>
    public string? FileName { get; set; }

    /// <summary>
    /// Holt oder setzt den Herz-Zustand der Karte; <c>null</c> = kein Herz (nicht angemeldet).
    /// </summary>
    public bool? Liked { get; set; }

    /// <summary>
    /// Holt oder setzt die Seite des Sets bzw. Titels, auf der die Karte steht (für Download- und Herz-Links).
    /// </summary>
    public int Page { get; set; } = 1;

    /// <summary>
    /// Holt oder setzt den Sprachfilter der Titelseite, über die die Karte geladen wurde (<c>null</c> = ohne Filter) – damit
    /// Anwenden und Herz sie auf derselben Seite wiederfinden.
    /// </summary>
    public string? Language { get; set; }
}
