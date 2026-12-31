using System.Text.Json;

namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Gespeicherte Staffel-Zuordnungen (staffel-zuordnung.json).
/// </summary>
public sealed class SeasonMaps
{
    private readonly object _lock = new();
    private Dictionary<Guid, SeasonMapEntry>? _data;

    private static string FilePath => Path.Combine(AppliedState.DataDir, "staffel-zuordnung.json");

    /// <summary>
    /// Holt die Zuordnung für genau diesen ThePosterDB-Titel (bei anderem Titel gilt sie nicht).
    /// </summary>
    /// <param name="seriesId">Die Serien-ID.</param>
    /// <param name="titleId">Die ThePosterDB-Titel-ID.</param>
    /// <returns>Die Zuordnung (Kopie) oder <c>null</c>.</returns>
    internal SeasonMapEntry? Get(Guid seriesId, string titleId)
    {
        lock (_lock)
        {
            return Load().TryGetValue(seriesId, out var e) && e.TitleId == titleId
                ? new SeasonMapEntry { TitleId = e.TitleId, Map = new Dictionary<int, int>(e.Map), Known = e.Known?.ToList() }
                : null;
        }
    }

    /// <summary>
    /// Speichert oder löscht die Zuordnung einer Serie.
    /// </summary>
    /// <param name="seriesId">Die Serien-ID.</param>
    /// <param name="titleId">Die ThePosterDB-Titel-ID.</param>
    /// <param name="map">Die Zuordnung; <c>null</c> = löschen.</param>
    /// <param name="known">Die Staffeln, die die Serie jetzt hat.</param>
    internal void Set(Guid seriesId, string titleId, Dictionary<int, int>? map, List<int>? known = null)
    {
        lock (_lock)
        {
            var d = Load();
            if (map is null)
            {
                d.Remove(seriesId);
            }
            else
            {
                d[seriesId] = new SeasonMapEntry { TitleId = titleId, Map = map, Known = known };
            }

            Directory.CreateDirectory(AppliedState.DataDir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(d));
            File.Move(tmp, FilePath, true);
        }
    }

    private Dictionary<Guid, SeasonMapEntry> Load()
    {
        if (_data is not null)
        {
            return _data;
        }

        try
        {
            _data = File.Exists(FilePath) ? JsonSerializer.Deserialize<Dictionary<Guid, SeasonMapEntry>>(File.ReadAllText(FilePath)) ?? [] : [];
        }
        catch (JsonException)
        {
            _data = [];
        }

        return _data;
    }
}
