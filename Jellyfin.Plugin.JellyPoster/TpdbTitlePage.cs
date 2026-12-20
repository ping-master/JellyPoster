namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Eine Seite einer ThePosterDB-Titelseite.
/// </summary>
/// <param name="Cards">Die Posterkarten der Seite.</param>
/// <param name="More">Ein Wert, der angibt, ob es weitere Seiten gibt.</param>
/// <param name="Seasons">Der Staffel-Filter der Seite (Wert → Anzeigename).</param>
/// <param name="Name">Der Name des Titels.</param>
/// <param name="Year">Das Jahr des Titels.</param>
/// <param name="Languages">Die Sprachen, die der Sprachfilter der Seite anbietet (ohne „all“; „txt“ = textlos).</param>
internal sealed record TpdbTitlePage(List<TpdbCard> Cards, bool More, List<KeyValuePair<string, string>> Seasons, string? Name, string? Year, List<string> Languages);
