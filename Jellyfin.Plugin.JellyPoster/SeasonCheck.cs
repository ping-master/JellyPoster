using System.Globalization;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Zählt ThePosterDB die Staffeln wie die Bibliothek? ThePosterDB folgt TMDb, die Bibliothek (Sonarr) TVDB – bei manchen Serien
/// sind das z. B. 5 Teile gegen 3 Staffeln, bei Animes oft Arcs gegen Staffeln. Weicht die Zählung ab, werden Staffel-Poster nur
/// mit einer gespeicherten Zuordnung vergeben (sonst kämen falsche Poster auf die Staffeln).
/// </summary>
internal sealed class SeasonCheck
{
    /// <summary>
    /// Die Zählung „keine Prüfung“ (Filme, Sammlungen): Staffel-Poster gelten unverändert.
    /// </summary>
    public static readonly SeasonCheck None = new() { Usable = true };

    /// <summary>
    /// Holt die Staffeln in der Bibliothek (ohne Specials).
    /// </summary>
    public List<int> Ours { get; init; } = [];

    /// <summary>
    /// Holt die Staffeln in der Auswahl der ThePosterDB-Titelseite (ohne Specials).
    /// </summary>
    public List<int> Theirs { get; init; } = [];

    /// <summary>
    /// Holt einen Wert, der angibt, ob ThePosterDB anders zählt als die Bibliothek.
    /// </summary>
    public bool Mismatch { get; init; }

    /// <summary>
    /// Holt einen Wert, der angibt, ob eine Zuordnung vom User gespeichert ist.
    /// </summary>
    public bool Manual { get; init; }

    /// <summary>
    /// Holt einen Wert, der angibt, ob Staffel-Poster zugeordnet werden dürfen (gleiche Zählung oder gespeicherte Zuordnung).
    /// </summary>
    public bool Usable { get; init; }

    /// <summary>
    /// Holt die Zuordnung Jellyfin-Staffel → ThePosterDB-Staffel (nur bei <see cref="Manual"/>).
    /// </summary>
    public Dictionary<int, int>? Map { get; init; }

    /// <summary>
    /// Bestimmt die Staffel-Zählung einer Gruppe gegenüber einer ThePosterDB-Titelseite.
    /// </summary>
    /// <param name="g">Die Gruppe.</param>
    /// <param name="page">Die erste Titelseite (mit Staffel-Auswahl).</param>
    /// <param name="titleId">Die ThePosterDB-Titel-ID.</param>
    /// <param name="maps">Die gespeicherten Zuordnungen.</param>
    /// <returns>Die Zählung.</returns>
    public static SeasonCheck For(PosterGroup g, TpdbTitlePage page, string titleId, SeasonMaps maps)
    {
        if (g.Item is not Series series)
        {
            return None;
        }

        var ours = g.Members.Select(m => m.Item).OfType<Season>().Where(x => x.IndexNumber is > 0).Select(x => x.IndexNumber!.Value).OrderBy(n => n).ToList();
        var theirs = page.Seasons.Select(kv => int.TryParse(kv.Key, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0)
            .Where(n => n > 0).Distinct().OrderBy(n => n).ToList();

        // Wir haben eine Staffel, die ThePosterDB nicht kennt – oder die Serie ist abgeschlossen, und ThePosterDB kennt mehr Staffeln.
        var mismatch = theirs.Count > 0 && (ours.Any(n => !theirs.Contains(n)) || (series.Status == SeriesStatus.Ended && theirs.Count > ours.Count));
        var saved = maps.Get(g.Item.Id, titleId);
        return new SeasonCheck
        {
            Ours = ours,
            Theirs = theirs,
            Mismatch = mismatch,
            Manual = saved is not null,
            Usable = saved is not null || !mismatch,
            Map = saved is null ? null : Extend(saved, ours, theirs, mismatch),
        };
    }

    /// <summary>
    /// Bestimmt die ThePosterDB-Staffel für eine Staffel der Bibliothek.
    /// </summary>
    /// <param name="ours">Die Staffelnummer in Jellyfin.</param>
    /// <returns>Die Staffelnummer auf ThePosterDB oder <c>null</c> = keine.</returns>
    public int? ToTpdb(int ours) => Map is not null ? (Map.TryGetValue(ours, out var t) ? t : null) : Usable || ours == 0 ? ours : null;

    // Eine gespeicherte Zuordnung kennt Staffeln nicht, die erst danach dazukamen (vorher blieben sie ohne Poster, und jedes Set galt
    // als unvollständig). Zählen beide Seiten bisher gleich (1 = 1, 2 = 2 …), gilt das auch für die neuen; sonst bleibt es beim User.
    private static Dictionary<int, int> Extend(SeasonMapEntry saved, List<int> ours, List<int> theirs, bool mismatch)
    {
        var map = saved.Map;
        if (map.Any(kv => kv.Key != kv.Value))
        {
            return map;
        }

        foreach (var n in ours)
        {
            var later = saved.Known is null ? !mismatch : !saved.Known.Contains(n);
            if (later && theirs.Contains(n))
            {
                map.TryAdd(n, n);
            }
        }

        return map;
    }
}
