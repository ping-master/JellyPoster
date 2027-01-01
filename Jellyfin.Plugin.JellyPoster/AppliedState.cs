using MediaBrowser.Controller.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Merkt sich, welches Element zuletzt aus welchem Set ein Poster bekam (data/jellyposter/applied.json).
/// </summary>
public sealed class AppliedState
{
    private readonly object _lock = new();
    private readonly ILogger<AppliedState> _logger;
    private Dictionary<Guid, AppliedRecord>? _data;

    /// <summary>
    /// Initialisiert eine neue Instanz der <see cref="AppliedState"/> Klasse.
    /// </summary>
    /// <param name="logger">Der Logger.</param>
    public AppliedState(ILogger<AppliedState> logger)
    {
        _logger = logger;
    }

    /// <summary>
    /// Holt den Datenordner des Plugins.
    /// </summary>
    internal static string DataDir => JellyPosterPlugin.Instance?.DataFolderPath ?? "/config/data/plugins/jellyposter";

    /// <summary>
    /// Holt den Ordner mit den gesicherten Postern vor dem ersten Setzen.
    /// </summary>
    internal static string BackupDir => Path.Combine(DataDir, "backup");

    private static string FilePath => Path.Combine(DataDir, "applied.json");

    /// <summary>
    /// Holt die Herkunft eines Elements.
    /// </summary>
    /// <param name="id">Die Element-ID.</param>
    /// <returns>Die Herkunft oder <c>null</c>.</returns>
    internal AppliedRecord? Get(Guid id)
    {
        lock (_lock)
        {
            return Load().GetValueOrDefault(id);
        }
    }

    /// <summary>
    /// Holt eine Kopie aller Herkunftsangaben.
    /// </summary>
    /// <returns>Element-ID → Herkunft.</returns>
    internal Dictionary<Guid, AppliedRecord> All()
    {
        lock (_lock)
        {
            return new Dictionary<Guid, AppliedRecord>(Load());
        }
    }

    /// <summary>
    /// Setzt oder löscht die Herkunft eines Elements und speichert sofort.
    /// </summary>
    /// <param name="id">Die Element-ID.</param>
    /// <param name="rec">Die Herkunft; <c>null</c> löscht sie.</param>
    internal void Set(Guid id, AppliedRecord? rec)
    {
        lock (_lock)
        {
            var d = Load();
            if (rec is null)
            {
                d.Remove(id);
            }
            else
            {
                d[id] = rec;
            }

            Save(d);
        }
    }

    /// <summary>
    /// Ergänzt bei älteren Einträgen (vor Version 1.1) einmalig den Fingerabdruck aus dem aktuellen Poster.
    /// Vorher wird applied.json einmal als applied.json.vor-fingerprint gesichert.
    /// </summary>
    /// <param name="current">Element-ID → aktuelles Poster.</param>
    internal void Backfill(IReadOnlyCollection<KeyValuePair<Guid, ItemImageInfo>> current)
    {
        if (current.Count == 0)
        {
            return;
        }

        lock (_lock)
        {
            var d = Load();
            var changed = false;
            foreach (var (id, info) in current)
            {
                if (d.TryGetValue(id, out var rec) && !rec.HasFingerprint)
                {
                    rec.ImagePath = info.Path;
                    rec.ImageDate = info.DateModified;
                    changed = true;
                }
            }

            if (!changed)
            {
                return;
            }

            var backup = FilePath + ".vor-fingerprint";
            if (System.IO.File.Exists(FilePath) && !System.IO.File.Exists(backup))
            {
                System.IO.File.Copy(FilePath, backup);
            }

            Save(d);
        }
    }

    private static void Save(Dictionary<Guid, AppliedRecord> d) => StateFile.Save(FilePath, d);

    private Dictionary<Guid, AppliedRecord> Load() => _data ??= StateFile.Load<Dictionary<Guid, AppliedRecord>>(FilePath, _logger) ?? [];
}
