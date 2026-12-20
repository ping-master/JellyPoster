namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Ein Titel der Bibliothek, für den ein Set Poster hat: Film, Serie (mit Staffeln) oder Sammlung (nur ihr eigenes Poster).
/// </summary>
internal sealed class SetLibraryRow
{
    /// <summary>
    /// Holt die Gruppe des Titels.
    /// </summary>
    public required PosterGroup Group { get; init; }

    /// <summary>
    /// Holt einen Wert, der angibt, ob nur das Hauptposter zählt (Sammlung: die Filme darin sind eigene Zeilen).
    /// </summary>
    public bool OnlyMain { get; init; }

    /// <summary>
    /// Holt die ThePosterDB-Titel-ID (nur bei Serien bestimmt).
    /// </summary>
    public string? TitleId { get; init; }

    /// <summary>
    /// Holt die Staffel-Zählung.
    /// </summary>
    public SeasonCheck Check { get; init; } = SeasonCheck.None;

    /// <summary>
    /// Holt einen Wert, der angibt, ob der ThePosterDB-Titel einer Serie nicht gefunden wurde – Staffel-Poster gibt es dann nicht.
    /// </summary>
    public bool SeasonsUnknown { get; init; }

    /// <summary>
    /// Holt einen Wert, der angibt, ob der Titel ausgeblendet ist.
    /// </summary>
    public bool Ignored { get; init; }

    /// <summary>
    /// Holt die Elemente, die ein Poster bekommen können.
    /// </summary>
    public required List<PosterMember> Targets { get; init; }

    /// <summary>
    /// Holt die Zuordnung Element → Poster aus dem Set (nur Targets).
    /// </summary>
    public required Dictionary<Guid, TpdbCard> Map { get; init; }

    /// <summary>
    /// Holt die Elemente, die das Poster aus dem Set schon haben.
    /// </summary>
    public HashSet<Guid> Same { get; } = [];

    /// <summary>
    /// Holt die benötigten Elemente (ohne Specials).
    /// </summary>
    public List<PosterMember> Needed => Targets.Where(m => !m.Specials).ToList();

    /// <summary>
    /// Holt die benötigten Elemente, für die das Set kein Poster hat.
    /// </summary>
    public List<PosterMember> Missing => Needed.Where(m => !Map.ContainsKey(m.Item.Id)).ToList();

    /// <summary>
    /// Holt einen Wert, der angibt, ob das Set alle benötigten Elemente abdeckt.
    /// </summary>
    public bool Complete => Needed.Count > 0 && Missing.Count == 0;

    /// <summary>
    /// Holt die Elemente mit Poster im Set, die noch nicht gleich sind.
    /// </summary>
    public List<PosterMember> Todo => Targets.Where(m => Map.ContainsKey(m.Item.Id) && !Same.Contains(m.Item.Id)).ToList();

    /// <summary>
    /// Holt einen Wert, der angibt, ob ein Set-Poster des Titels nachträglich in Jellyfin ersetzt wurde.
    /// </summary>
    public bool HasReplaced => Targets.Any(m => m.Replaced);

    /// <summary>
    /// Bestimmt andere Ersteller in der ganzen Gruppe (bei Sammlungen auch die Filme) – dann nicht ungefragt ersetzen.
    /// </summary>
    /// <param name="uploader">Der Ersteller des Sets.</param>
    /// <returns>Die anderen Ersteller.</returns>
    public List<string> OtherCreators(string? uploader) => Group.Members
        .Where(m => m.Covered && m.Creator is not null && !Same.Contains(m.Item.Id) && !string.Equals(m.Creator, uploader, StringComparison.OrdinalIgnoreCase))
        .Select(m => m.Creator!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>
    /// Prüft, ob der Titel zum Anwenden vorgeschlagen wird: nicht ausgeblendet, etwas zu tun, das Set deckt alles ab (Specials
    /// ausgenommen), kein Set-Poster eines anderen Erstellers und kein nachträglich ersetztes Poster – so bleibt jede Serie
    /// bzw. Sammlung einheitlich und eine Entscheidung von Hand wird nicht überschrieben.
    /// </summary>
    /// <param name="uploader">Der Ersteller des Sets.</param>
    /// <returns><c>true</c>, wenn vorgeschlagen.</returns>
    public bool Suggested(string? uploader) => !Ignored && !HasReplaced && Todo.Count > 0 && Complete && OtherCreators(uploader).Count == 0;
}
