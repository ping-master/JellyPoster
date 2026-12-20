namespace Jellyfin.Plugin.JellyPoster.Api;

/// <summary>
/// Anfrage, ein Element in der Übersicht auszublenden oder wieder einzublenden.
/// </summary>
public sealed class IgnoreRequest
{
    /// <summary>
    /// Holt oder setzt die ID des Elements.
    /// </summary>
    public Guid ItemId { get; set; }

    /// <summary>
    /// Holt oder setzt einen Wert, der angibt, ob das Element ausgeblendet (<c>true</c>) oder wieder eingeblendet wird.
    /// </summary>
    public bool Ignore { get; set; } = true;
}
