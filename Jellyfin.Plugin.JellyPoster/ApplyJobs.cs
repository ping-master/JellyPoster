using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Hintergrundaufträge: Reihe und „Set für die ganze Bibliothek“ setzen viele Titel nacheinander. Das läuft am Server, damit
/// man die Seite verlassen oder schließen kann; die Oberfläche fragt nur den Fortschritt ab. Aufträge laufen einzeln
/// nacheinander und bleiben nach dem Ende 30 Minuten abrufbar (nur im Speicher, ein Neustart beendet sie).
/// </summary>
public sealed class ApplyJobs : IDisposable
{
    private static readonly TimeSpan KeepFinished = TimeSpan.FromMinutes(30);

    private readonly PosterApplier _applier;
    private readonly TpdbClient _tpdb;
    private readonly RememberedSets _remembered;
    private readonly ILogger<ApplyJobs> _logger;
    private readonly CancellationToken _stopping;
    private readonly ConcurrentDictionary<string, ApplyJob> _jobs = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _queue = new(1, 1);

    /// <summary>
    /// Initialisiert eine neue Instanz der <see cref="ApplyJobs"/> Klasse.
    /// </summary>
    /// <param name="applier">Der Poster-Setzer.</param>
    /// <param name="tpdb">Der ThePosterDB-Zugang.</param>
    /// <param name="remembered">Die gemerkten Sets.</param>
    /// <param name="lifetime">Die Server-Laufzeit (Aufträge enden mit dem Server).</param>
    /// <param name="logger">Der Logger.</param>
    public ApplyJobs(PosterApplier applier, TpdbClient tpdb, RememberedSets remembered, IHostApplicationLifetime lifetime, ILogger<ApplyJobs> logger)
    {
        ArgumentNullException.ThrowIfNull(lifetime);
        _applier = applier;
        _tpdb = tpdb;
        _remembered = remembered;
        _logger = logger;
        _stopping = lifetime.ApplicationStopping;
    }

    /// <inheritdoc />
    public void Dispose() => _queue.Dispose();

    /// <summary>
    /// Legt einen Auftrag an und startet ihn (bzw. reiht ihn hinter laufende ein).
    /// </summary>
    /// <param name="kind">Die Art: „reihe“ oder „set“.</param>
    /// <param name="title">Der Titel für die Anzeige.</param>
    /// <param name="context">Die Ansicht, aus der er gestartet wurde.</param>
    /// <param name="setId">Das Set, das danach gemerkt wird (wenn etwas gesetzt wurde); <c>null</c> = keins.</param>
    /// <param name="steps">Die Titel.</param>
    /// <returns>Der Auftrag.</returns>
    internal ApplyJob Start(string kind, string title, string? context, string? setId, IReadOnlyList<ApplyJobStep> steps)
    {
        Prune();
        var job = new ApplyJob(Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture), kind, title, context, setId, steps);
        _jobs[job.Id] = job;
        _logger.JobStarted(title, steps.Count);

        // Task.Run nimmt den ExecutionContext mit – damit auch Localizer.Current: Meldungen des Auftrags in der Sprache dessen, der ihn startete.
        _ = Task.Run(() => RunAsync(job), CancellationToken.None).ContinueWith(
            t => _logger.JobCrashed(t.Exception!, job.Title),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted,
            TaskScheduler.Default);
        return job;
    }

    /// <summary>
    /// Holt die laufenden und die in den letzten 30 Minuten beendeten Aufträge, neueste zuerst.
    /// </summary>
    /// <returns>Die Aufträge.</returns>
    internal IReadOnlyList<ApplyJob> Recent()
    {
        Prune();
        return _jobs.Values.OrderByDescending(j => j.Created).ToList();
    }

    /// <summary>
    /// Merkt ein Set, falls es noch nicht gemerkt ist – neue Titel daraus versorgt dann die Automatik.
    /// </summary>
    /// <param name="setId">Die ThePosterDB-Set-ID.</param>
    /// <returns><c>true</c>, wenn das Set jetzt neu gemerkt wurde.</returns>
    internal async Task<bool> RememberAsync(string setId)
    {
        if (_remembered.Get(setId) is not null)
        {
            return false;
        }

        var set = await _tpdb.SetStructureAsync(setId, _stopping).ConfigureAwait(false);
        _remembered.Set(setId, new RememberedSet { Title = set.Title, Uploader = set.Uploader, Since = DateTime.UtcNow });
        _logger.SetRemembered(set.Title, setId, set.Uploader);
        return true;
    }

    private async Task RunAsync(ApplyJob job)
    {
        try
        {
            await _queue.WaitAsync(_stopping).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            job.Finish(true);
            return;
        }

        var clean = false;
        try
        {
            var zipSets = await PlanZipsAsync(job).ConfigureAwait(false);
            foreach (var step in job.Steps)
            {
                _stopping.ThrowIfCancellationRequested();
                job.Begin(step.Label);
                var throttled = false;
                try
                {
                    var r = await _applier.ApplySetAsync(step.ItemId, step.SetId, step.TitleId, step.PosterIds, _stopping, zipSets).ConfigureAwait(false);
                    job.StepDone(r.Ok, r.Errors.Select(e => new ApplyError(step.Label + " – " + e.Label, e.Message)));
                    throttled = r.Throttled;
                }
                catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or InvalidDataException or IOException)
                {
                    _logger.JobStepFailed(ex, step.Label, job.Title);
                    job.StepDone(0, [new ApplyError(step.Label, ex.Message)]);
                }

                if (throttled)
                {
                    job.AddError(new ApplyError(Localizer.T("label.job"), Localizer.T("err.jobThrottled")));
                    break;
                }

                if (_tpdb.Session.LoggedInAs is null)
                {
                    job.AddError(new ApplyError(Localizer.T("label.job"), Localizer.T("err.jobExpired")));
                    break;
                }
            }

            await RememberAsync(job).ConfigureAwait(false);
            clean = true;
            job.Finish(false);
        }
        catch (OperationCanceledException)
        {
            clean = true;
            job.Finish(true);
        }
        finally
        {
            // Nie einen Auftrag als „läuft“ hängen lassen; die Ausnahme selbst loggt die Fortsetzung in Start.
            if (!clean)
            {
                job.AddError(new ApplyError(Localizer.T("label.job"), Localizer.T("err.jobCrashed")));
                job.Finish(false);
            }

            _queue.Release();
            var s = job.Snapshot();
            _logger.JobFinished(job.Title, s.State == "cancelled" ? "cancelled" : "finished", s.Ok, s.Errors.Count);
        }
    }

    // Mehrere Titel aus demselben Set (z. B. Set für die ganze Bibliothek): die Poster über alle Titel zählen – lohnt sich das ZIP,
    // wird es einmal geladen und für alle Titel benutzt. Die Set-Seiten bleiben im Cache, die Schritte laden sie nicht noch einmal.
    private async Task<HashSet<string>> PlanZipsAsync(ApplyJob job)
    {
        var plan = new HashSet<string>(StringComparer.Ordinal);
        foreach (var g in job.Steps.GroupBy(st => st.SetId, StringComparer.Ordinal).Where(g => g.Skip(1).Any()))
        {
            try
            {
                var set = await _tpdb.Session.SetAsync(g.Key, false, _stopping).ConfigureAwait(false);
                plan.UnionWith(SetArchives.Plan(set, g.SelectMany(st => st.PosterIds)));
            }
            catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or IOException or ArgumentException)
            {
                _logger.JobStepFailed(ex, "preparation", job.Title);   // die Schritte laden dann selbst
            }
        }

        return plan;
    }

    // Set merken, wenn etwas daraus gesetzt wurde und es noch nicht gemerkt ist.
    private async Task RememberAsync(ApplyJob job)
    {
        if (job.SetId is not { } setId || job.Ok == 0)
        {
            return;
        }

        try
        {
            if (await RememberAsync(setId).ConfigureAwait(false))
            {
                job.MarkRemembered();
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or IOException)
        {
            job.AddError(new ApplyError(Localizer.T("label.job"), Localizer.T("setlib.rememberFailed") + " " + ex.Message));
        }
    }

    private void Prune()
    {
        var limit = DateTime.UtcNow - KeepFinished;
        foreach (var (id, job) in _jobs)
        {
            if (job.Finished is DateTime f && f < limit)
            {
                _jobs.TryRemove(id, out _);
            }
        }
    }
}
