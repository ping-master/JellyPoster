using System.Net;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Set-ZIPs statt vieler Einzel-Downloads: Braucht man viele Poster eines Sets, lädt ein Download das ganze Set (ThePosterDB bremst
/// Einzel-Downloads nach etwa 20 in kurzer Zeit). Die ZIPs liegen kurz im Jellyfin-Cache, damit ein Auftrag über viele Titel das ZIP
/// nur einmal lädt, und werden nach 15 Minuten ohne Benutzung gelöscht.
/// </summary>
public sealed class SetArchives : IDisposable
{
    private const long MaxZipBytes = 2L * 1024 * 1024 * 1024;
    private static readonly TimeSpan Keep = TimeSpan.FromMinutes(15);

    private readonly string _dir;
    private readonly ILogger<SetArchives> _logger;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly Dictionary<string, (SetArchive? Archive, DateTime Used)> _zips = new(StringComparer.Ordinal);
    private readonly Timer _timer;

    /// <summary>
    /// Initialisiert eine neue Instanz der <see cref="SetArchives"/> Klasse und räumt Reste eines früheren Laufs weg.
    /// </summary>
    /// <param name="paths">Die Server-Pfade (für den Cache-Ordner).</param>
    /// <param name="logger">Der Logger.</param>
    public SetArchives(IApplicationPaths paths, ILogger<SetArchives> logger)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _dir = Path.Combine(paths.CachePath, "jellyposter-zips");
        _logger = logger;
        DeleteAll();
        _timer = new Timer(_ => PruneIfIdle(), null, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _timer.Dispose();
        _lock.Dispose();
        DeleteAll();
    }

    /// <summary>
    /// Ob sich das ZIP lohnt: ab 2 Postern, wenn es mindestens die Hälfte des Sets oder 8 Poster sind (sonst lädt das ZIP vor allem Unnötiges).
    /// </summary>
    /// <param name="needed">Gebrauchte Poster aus dem Set.</param>
    /// <param name="total">Poster im Set.</param>
    /// <returns><c>true</c> = ZIP laden.</returns>
    internal static bool Worth(int needed, int total) => needed >= 2 && (needed * 2 >= total || needed >= 8);

    /// <summary>
    /// Die Sets (Haupt- und Zusatz-Sets der Seite), deren ZIP sich für diese Poster lohnt.
    /// </summary>
    /// <param name="set">Das Set mit seinen Karten.</param>
    /// <param name="posterIds">Die gebrauchten Poster.</param>
    /// <returns>Die Set-IDs.</returns>
    internal static HashSet<string> Plan(TpdbSet set, IEnumerable<string> posterIds)
    {
        var cards = new Dictionary<string, TpdbCard>(StringComparer.Ordinal);
        foreach (var c in set.Posters)
        {
            cards.TryAdd(c.PosterId, c);
        }

        var needed = posterIds.Distinct(StringComparer.Ordinal).Where(cards.ContainsKey).GroupBy(id => GroupOf(set, cards[id]), StringComparer.Ordinal);
        var plan = new HashSet<string>(StringComparer.Ordinal);
        foreach (var g in needed)
        {
            var inGroup = set.Posters.Where(c => GroupOf(set, c) == g.Key).ToList();
            var total = Math.Max(inGroup.Count, inGroup.Max(c => c.SetCount));
            if (TpdbClient.IsId(g.Key) && Worth(g.Count(), total))
            {
                plan.Add(g.Key);
            }
        }

        return plan;
    }

    /// <summary>
    /// Das ZIP, zu dem eine Karte gehört (Zusatz-Sets haben ein eigenes).
    /// </summary>
    /// <param name="set">Das Set der Seite.</param>
    /// <param name="card">Die Karte.</param>
    /// <returns>Die Set-ID des ZIPs.</returns>
    internal static string GroupOf(TpdbSet set, TpdbCard card) => card.SetId ?? set.Id;

    /// <summary>
    /// Holt ein Set-ZIP aus dem Cache oder lädt es. Ging das Laden eben schon schief, wird es 15 Minuten nicht erneut versucht.
    /// </summary>
    /// <param name="s">Die ThePosterDB-Sitzung.</param>
    /// <param name="pageUrls">Die Seiten, auf denen der Link zum ZIP stehen kann.</param>
    /// <param name="zipSetId">Die Set-ID des ZIPs.</param>
    /// <param name="ct">Das Abbruch-Token.</param>
    /// <returns>Das ZIP oder <c>null</c> = einzeln laden.</returns>
    /// <exception cref="HttpRequestException">ThePosterDB bremst (HTTP 429).</exception>
    /// <exception cref="InvalidOperationException">Die Sitzung ist abgelaufen.</exception>
    internal async Task<SetArchive?> GetAsync(TpdbSession s, IReadOnlyList<string> pageUrls, string zipSetId, CancellationToken ct)
    {
        if (!TpdbClient.IsId(zipSetId))
        {
            return null;
        }

        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Prune();
            if (_zips.TryGetValue(zipSetId, out var known))
            {
                _zips[zipSetId] = (known.Archive, DateTime.UtcNow);
                return known.Archive;
            }

            Directory.CreateDirectory(_dir);
            var file = Path.Combine(_dir, zipSetId + ".zip");
            var part = file + ".part";
            try
            {
                var bytes = await s.DownloadSetZipAsync(pageUrls, zipSetId, part, MaxZipBytes, ct).ConfigureAwait(false);
                File.Move(part, file, true);
                var zip = SetArchive.Open(file);
                _zips[zipSetId] = (zip, DateTime.UtcNow);
                _logger.SetZipLoaded(zipSetId, zip.Count, bytes / (1024 * 1024));
                return zip;
            }
            catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests)
            {
                TryDelete(part);
                throw;
            }
            catch (InvalidOperationException) when (s.LoggedInAs is null)
            {
                TryDelete(part);
                throw;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                TryDelete(part);
                throw;
            }
            catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or InvalidDataException or IOException or UnauthorizedAccessException or OperationCanceledException)
            {
                // auch eine Zeitüberschreitung des Clients (OperationCanceledException ohne Abbruch): dann einzeln laden
                TryDelete(part);
                TryDelete(file);
                _zips[zipSetId] = (null, DateTime.UtcNow);
                _logger.SetZipUnavailable(ex, zipSetId);
                return null;
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // bleibt liegen; beim nächsten Start wird der Ordner geleert
        }
    }

    // Läuft vom Zeitgeber: nur aufräumen, wenn gerade kein ZIP geladen wird.
    private void PruneIfIdle()
    {
        try
        {
            if (!_lock.Wait(0))
            {
                return;
            }

            try
            {
                Prune();
            }
            finally
            {
                _lock.Release();
            }
        }
        catch (ObjectDisposedException)
        {
            // Server endet gerade – nie eine Ausnahme aus dem Zeitgeber werfen
        }
    }

    private void Prune()
    {
        var limit = DateTime.UtcNow - Keep;
        foreach (var id in _zips.Where(kv => kv.Value.Used < limit).Select(kv => kv.Key).ToList())
        {
            _zips.Remove(id);
            TryDelete(Path.Combine(_dir, id + ".zip"));
        }
    }

    // Nur der eigene Ordner, nur eigene Dateien (*.zip, *.part).
    private void DeleteAll()
    {
        if (!Directory.Exists(_dir))
        {
            return;
        }

        foreach (var f in Directory.EnumerateFiles(_dir, "*.zip").Concat(Directory.EnumerateFiles(_dir, "*.part")).ToList())
        {
            TryDelete(f);
        }
    }
}
