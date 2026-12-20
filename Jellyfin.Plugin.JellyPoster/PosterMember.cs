using MediaBrowser.Controller.Entities;

namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Ein Element einer Serie oder Sammlung (Serienposter, Staffel, Film) und woher sein Poster stammt.
/// </summary>
internal sealed class PosterMember
{
    /// <summary>
    /// Holt das Element.
    /// </summary>
    public required BaseItem Item { get; init; }

    /// <summary>
    /// Holt die Art des Elements; daraus wird die Bezeichnung übersetzt.
    /// </summary>
    public required MemberRole Role { get; init; }

    /// <summary>
    /// Holt die Staffelnummer (nur bei <see cref="MemberRole.Season"/>; 0 = Specials).
    /// </summary>
    public int SeasonNumber { get; init; }

    /// <summary>
    /// Holt den festen Namen eines Teils (Film oder Serie einer Sammlung, „Titel (Jahr)“).
    /// </summary>
    public string? Name { get; init; }

    /// <summary>
    /// Holt die Bezeichnung für die Anzeige in der Sprache der laufenden Anfrage („Serienposter“, „Staffel 2“ …). Sie wird bei
    /// jedem Abruf übersetzt, weil die Gruppen zwischengespeichert sind.
    /// </summary>
    public string Label => Role switch
    {
        MemberRole.SeriesPoster => Localizer.T("label.seriesPoster"),
        MemberRole.Season => Specials ? Localizer.T("label.specials") : Localizer.T("label.season", ("n", SeasonNumber)),
        MemberRole.MoviePoster => Localizer.T("label.moviePoster"),
        MemberRole.CollectionPoster => Localizer.T("label.collectionPoster"),
        _ => Name ?? Item.Name,
    };

    /// <summary>
    /// Holt einen Wert, der angibt, ob das Element die Specials-Staffel ist.
    /// </summary>
    public bool Specials => Role == MemberRole.Season && SeasonNumber == 0;

    /// <summary>
    /// Holt oder setzt einen Wert, der angibt, ob das Poster aus einem Set stammt (Plugin, Import-Plan oder als „schon gleich“ erkannt).
    /// </summary>
    public bool Covered { get; set; }

    /// <summary>
    /// Holt oder setzt einen Wert, der angibt, ob ein gesetztes Set-Poster danach in Jellyfin ersetzt wurde (von Hand oder durch eine Aktualisierung).
    /// Solche Poster gelten nicht als Lücke und werden von der Automatik nicht überschrieben.
    /// </summary>
    public bool Replaced { get; set; }

    /// <summary>
    /// Holt oder setzt den Ersteller des Set-Posters.
    /// </summary>
    public string? Creator { get; set; }

    /// <summary>
    /// Holt oder setzt den Anzeigenamen des Sets.
    /// </summary>
    public string? PackName { get; set; }

    /// <summary>
    /// Holt oder setzt den Zeitpunkt, zu dem das Poster gesetzt wurde.
    /// </summary>
    public DateTime? At { get; set; }
}
