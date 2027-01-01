using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Gemerkte Sets (gemerkte-sets.json), Schlüssel = Set-ID.
/// </summary>
public sealed class RememberedSets
{
    private readonly object _lock = new();
    private readonly ILogger<RememberedSets> _logger;
    private Dictionary<string, RememberedSet>? _data;

    /// <summary>
    /// Initialisiert eine neue Instanz der <see cref="RememberedSets"/> Klasse.
    /// </summary>
    /// <param name="logger">Der Logger.</param>
    public RememberedSets(ILogger<RememberedSets> logger)
    {
        _logger = logger;
    }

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

            StateFile.Save(FilePath, d);
        }
    }

    private Dictionary<string, RememberedSet> Load() =>
        _data ??= new Dictionary<string, RememberedSet>(StateFile.Load<Dictionary<string, RememberedSet>>(FilePath, _logger) ?? [], StringComparer.Ordinal);
}
