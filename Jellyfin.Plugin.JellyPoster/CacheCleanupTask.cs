using MediaBrowser.Controller.Configuration;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Hält die Caches des Plugins klein (siehe <see cref="TpdbClient.CleanCaches"/>): Vorschaubilder, die 60 Tage nicht gebraucht wurden,
/// und darüber hinaus die ältesten, bis höchstens 1 GB übrig ist; abgelaufene Sets, Temp-Reste und Signaturen früherer Poster-Stände.
/// Was fehlt, wird beim nächsten Gebrauch neu geladen. Läuft wöchentlich, unabhängig von der Staffel-Automatik.
/// </summary>
public class CacheCleanupTask : IScheduledTask
{
    private readonly ILogger<CacheCleanupTask> _logger;

    /// <summary>
    /// Initialisiert eine neue Instanz der <see cref="CacheCleanupTask"/> Klasse.
    /// </summary>
    /// <param name="config">Die Servereinstellungen (Anzeigesprache für Texte ohne Anfrage).</param>
    /// <param name="logger">Der Logger.</param>
    public CacheCleanupTask(IServerConfigurationManager config, ILogger<CacheCleanupTask> logger)
    {
        ArgumentNullException.ThrowIfNull(config);
        Localizer.ServerLanguage = () => config.Configuration.UICulture;
        _logger = logger;
    }

    /// <inheritdoc />
    public string Name => Localizer.T("task.cleanupName");

    /// <inheritdoc />
    public string Key => "JellyPosterCacheCleanup";

    /// <inheritdoc />
    public string Description => Localizer.T("task.cleanupDescription");

    /// <inheritdoc />
    public string Category => "JellyPoster";

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() =>
        [new TaskTriggerInfo { Type = TaskTriggerInfoType.WeeklyTrigger, DayOfWeek = DayOfWeek.Sunday, TimeOfDayTicks = TimeSpan.FromHours(4).Ticks }];

    /// <inheritdoc />
    public Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(progress);
        var (files, bytes, left) = TpdbClient.CleanCaches(cancellationToken);
        progress.Report(80);
        if (ImageTools.PruneSignatures() > 0)
        {
            ImageTools.SaveSignatures();
        }

        progress.Report(100);
        _logger.CacheCleaned(files, bytes / (1024 * 1024), left / (1024 * 1024));
        return Task.CompletedTask;
    }
}
