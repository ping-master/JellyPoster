using System.Text.Json;

namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Elemente, die bei den Vorschlägen und der Staffel-Automatik bewusst übergangen werden (ignoriert.json).
/// </summary>
public sealed class IgnoreList
{
    private readonly object _lock = new();
    private HashSet<Guid>? _data;

    /// <summary>
    /// Holt die Zahl der ausgeblendeten Elemente.
    /// </summary>
    internal int Count
    {
        get
        {
            lock (_lock)
            {
                return Load().Count;
            }
        }
    }

    private static string FilePath => Path.Combine(AppliedState.DataDir, "ignoriert.json");

    /// <summary>
    /// Prüft, ob ein Element ausgeblendet ist.
    /// </summary>
    /// <param name="id">Die Element-ID.</param>
    /// <returns><c>true</c>, wenn ausgeblendet.</returns>
    internal bool Contains(Guid id)
    {
        lock (_lock)
        {
            return Load().Contains(id);
        }
    }

    /// <summary>
    /// Blendet ein Element aus oder wieder ein.
    /// </summary>
    /// <param name="id">Die Element-ID.</param>
    /// <param name="ignore">Ein Wert, der angibt, ob das Element ausgeblendet wird.</param>
    internal void Set(Guid id, bool ignore)
    {
        lock (_lock)
        {
            var d = Load();
            if (ignore ? d.Add(id) : d.Remove(id))
            {
                Directory.CreateDirectory(AppliedState.DataDir);
                var tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(d));
                File.Move(tmp, FilePath, true);
            }
        }
    }

    private HashSet<Guid> Load()
    {
        if (_data is not null)
        {
            return _data;
        }

        try
        {
            _data = File.Exists(FilePath) ? JsonSerializer.Deserialize<HashSet<Guid>>(File.ReadAllText(FilePath)) ?? [] : [];
        }
        catch (JsonException)
        {
            _data = [];
        }

        return _data;
    }
}
