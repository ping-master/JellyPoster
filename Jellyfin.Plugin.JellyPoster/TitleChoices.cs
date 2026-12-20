using System.Text.Json;

namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Von Hand gewählter ThePosterDB-Titel je Element, wenn es eine Serie dort mehrfach gibt (titel-wahl.json).
/// </summary>
public sealed class TitleChoices
{
    private readonly object _lock = new();
    private Dictionary<Guid, string>? _data;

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

            Directory.CreateDirectory(AppliedState.DataDir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(d));
            File.Move(tmp, FilePath, true);
        }
    }

    private Dictionary<Guid, string> Load()
    {
        if (_data is not null)
        {
            return _data;
        }

        try
        {
            _data = File.Exists(FilePath) ? JsonSerializer.Deserialize<Dictionary<Guid, string>>(File.ReadAllText(FilePath)) ?? [] : [];
        }
        catch (JsonException)
        {
            _data = [];
        }

        return _data;
    }
}
