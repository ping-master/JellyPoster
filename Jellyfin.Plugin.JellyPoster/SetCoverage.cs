namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Wie gut ein Set eine Serie, eine Sammlung oder einen Film abdeckt.
/// </summary>
/// <param name="Covered">Die Zahl der abgedeckten Elemente.</param>
/// <param name="Needed">Die Zahl der benötigten Elemente.</param>
/// <param name="Missing">Die Bezeichnungen der fehlenden Elemente.</param>
internal sealed record SetCoverage(int Covered, int Needed, List<string> Missing)
{
    /// <summary>
    /// Holt einen Wert, der angibt, ob das Set alle benötigten Elemente abdeckt.
    /// </summary>
    public bool Complete => Needed > 0 && Covered >= Needed;
}
