using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Von Hand gewählter ThePosterDB-Titel je Element, wenn es eine Serie dort mehrfach gibt (titel-wahl.json).
/// </summary>
public sealed class TitleChoices
{
    private readonly object _lock = new();
    private readonly ILogger<TitleChoices> _logger;
    private Dictionary<Guid, string>? _data;

    /// <summary>
    /// Initialisiert eine neue Instanz der <see cref="TitleChoices"/> Klasse.
    /// </summary>
    /// <param name="logger">Der Logger.</param>
    public TitleChoices(ILogger<TitleChoices> logger)
    {
        _logger = logger;
    }

    private static string FilePath => Path.Combine(AppliedState.DataDir, "titel-wahl.json");

    /// <summary>
    /// Holt den gewählten Titel eines Elements.
    /// </summary>
    /// <param name="itemId">Die Element-ID.</param>
    /// <returns>Die ThePosterDB-Titel-ID oder <c>null</c>.</returns>
    internal string? Get(Guid itemId)
    {
        lock (_lock)
        {
            return Load().GetValueOrDefault(itemId);
        }
    }

    /// <summary>
    /// Speichert oder löscht den gewählten Titel eines Elements.
    /// </summary>
    /// <param name="itemId">Die Element-ID.</param>
    /// <param name="titleId">Die ThePosterDB-Titel-ID; <c>null</c> = wieder automatisch.</param>
    internal void Set(Guid itemId, string? titleId)
    {
        lock (_lock)
        {
            var d = Load();
            if (titleId is null)
            {
                d.Remove(itemId);
            }
            else
            {
                d[itemId] = titleId;
            }

            StateFile.Save(FilePath, d);
        }
    }

    private Dictionary<Guid, string> Load() => _data ??= StateFile.Load<Dictionary<Guid, string>>(FilePath, _logger) ?? [];
}
