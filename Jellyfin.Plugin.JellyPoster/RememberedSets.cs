using System.Text.Json;

namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Gemerkte Sets (gemerkte-sets.json), Schlüssel = Set-ID.
/// </summary>
public sealed class RememberedSets
{
    private readonly object _lock = new();
    private Dictionary<string, RememberedSet>? _data;

    private static string FilePath => Path.Combine(AppliedState.DataDir, "gemerkte-sets.json");

    /// <summary>
    /// Holt ein gemerktes Set.
    /// </summary>
    /// <param name="setId">Die Set-ID.</param>
    /// <returns>Das gemerkte Set oder <c>null</c>.</returns>
    internal RememberedSet? Get(string setId)
    {
        lock (_lock)
        {
            return Load().GetValueOrDefault(setId);
        }
    }

    /// <summary>
    /// Holt eine Kopie aller gemerkten Sets.
    /// </summary>
    /// <returns>Set-ID → gemerktes Set.</returns>
    internal Dictionary<string, RememberedSet> All()
    {
        lock (_lock)
        {
            return new Dictionary<string, RememberedSet>(Load(), StringComparer.Ordinal);
        }
    }

    /// <summary>
    /// Merkt ein Set (ein bestehender Eintrag behält sein „seit“) bzw. vergisst es mit <c>null</c>.
    /// </summary>
    /// <param name="setId">Die Set-ID.</param>
    /// <param name="entry">Der Eintrag; <c>null</c> = vergessen.</param>
    internal void Set(string setId, RememberedSet? entry)
    {
        lock (_lock)
        {
            var d = Load();
            if (entry is null)
            {
                if (!d.Remove(setId))
                {
                    return;
                }
            }
            else if (d.TryGetValue(setId, out var old))
            {
                old.Title = entry.Title.Length > 0 ? entry.Title : old.Title;
                old.Uploader = entry.Uploader ?? old.Uploader;
                old.LastRun = entry.LastRun ?? old.LastRun;
                old.AutoApplied = Math.Max(old.AutoApplied, entry.AutoApplied);
            }
            else
            {
                d[setId] = entry;
            }

            Directory.CreateDirectory(AppliedState.DataDir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(d));
            File.Move(tmp, FilePath, true);
        }
    }

    private Dictionary<string, RememberedSet> Load()
    {
        if (_data is not null)
        {
            return _data;
        }

        try
        {
            _data = File.Exists(FilePath)
                ? new Dictionary<string, RememberedSet>(JsonSerializer.Deserialize<Dictionary<string, RememberedSet>>(File.ReadAllText(FilePath)) ?? [], StringComparer.Ordinal)
                : new Dictionary<string, RememberedSet>(StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            _data = new Dictionary<string, RememberedSet>(StringComparer.Ordinal);
        }

        return _data;
    }
}
