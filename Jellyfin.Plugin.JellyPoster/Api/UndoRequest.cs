namespace Jellyfin.Plugin.JellyPoster.Api;

/// <summary>
/// Anfrage, die gesetzten Poster mehrerer Elemente auf den Stand vor dem Plugin zurückzusetzen.
/// </summary>
public sealed class UndoRequest
{
    /// <summary>
    /// Holt die IDs der Elemente, deren Poster zurückgesetzt werden.
    /// </summary>
    public IReadOnlyList<Guid> ItemIds { get; init; } = [];
}
