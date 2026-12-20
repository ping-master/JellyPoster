using MediaBrowser.Controller.Entities;

namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Serie, Sammlung oder Film mit ihren Elementen und der Herkunft ihrer Poster.
/// </summary>
internal sealed class PosterGroup
{
    /// <summary>
    /// Holt das Hauptelement (Serie, Sammlung oder Film).
    /// </summary>
    public required BaseItem Item { get; init; }

    /// <summary>
    /// Holt die Art für die Anzeige („Serie“, „Sammlung“, „Film“).
    /// </summary>
    public required string Kind { get; init; }

    /// <summary>
    /// Holt die Elemente der Gruppe (Hauptposter zuerst).
    /// </summary>
    public required List<PosterMember> Members { get; init; }

    /// <summary>
    /// Holt oder setzt den Ersteller, aus dem die meisten Poster stammen – in diesem Stil sollen Lücken gefüllt werden.
    /// </summary>
    public string? Origin { get; set; }

    /// <summary>
    /// Holt oder setzt den Anzeigenamen des Sets, aus dem die meisten Poster stammen.
    /// </summary>
    public string? OriginSet { get; set; }

    /// <summary>
    /// Holt oder setzt, seit wann die Gruppe Poster dieses Erstellers hat.
    /// </summary>
    public DateTime Since { get; set; }

    /// <summary>
    /// Holt die Zahl der Elemente mit Set-Poster.
    /// </summary>
    public int CoveredCount => Members.Count(m => m.Covered);

    /// <summary>
    /// Holt die fehlenden Poster ohne Specials (Specials fehlen in vielen Sets und zählen nicht als Lücke)
    /// und ohne nachträglich ersetzte (die sind gewollt anders).
    /// </summary>
    public List<PosterMember> Missing => Members.Where(m => !m.Covered && !m.Specials && !m.Replaced).ToList();

    /// <summary>
    /// Holt den Status: „ohne“ = noch keine Set-Poster, „luecke“ = teilweise, „gemischt“ bzw. „einheitlich“ = vollständig.
    /// Nachträglich ersetzte Poster zählen als „gemischt“ (gewollt anders, kein Kandidat für Vorschläge).
    /// </summary>
    public string Status
    {
        get
        {
            if (CoveredCount == 0 && !Members.Any(m => m.Replaced))
            {
                return "ohne";
            }

            if (Missing.Count > 0)
            {
                return "luecke";
            }

            var creators = Members.Where(m => m.Creator is not null).Select(m => m.Creator!).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            return creators > 1 || Members.Any(m => m.Replaced) ? "gemischt" : "einheitlich";
        }
    }

    /// <summary>
    /// Holt den Zeitpunkt, zu dem zuletzt etwas zur Gruppe hinzukam.
    /// </summary>
    public DateTime LastAdded => Item is Folder f && f.DateLastMediaAdded is DateTime d && d > DateTime.MinValue ? d : Item.DateCreated;
}
