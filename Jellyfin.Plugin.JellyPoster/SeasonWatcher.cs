using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Startet die Aufgabe „Neue Staffeln mit Postern versorgen“ kurz nachdem Staffeln, Serien, Filme oder Sammlungen
/// dazugekommen sind (20 Minuten nach dem letzten Zugang, damit der Bibliotheksscan und die Metadaten fertig sind).
/// </summary>
public sealed class SeasonWatcher : IHostedService, IDisposable
{
    private static readonly TimeSpan Delay = TimeSpan.FromMinutes(20);
    private readonly ILibraryManager _libraryManager;
    private readonly ITaskManager _taskManager;
    private readonly ILogger<SeasonWatcher> _logger;
    private readonly Timer _timer;

    /// <summary>
    /// Initialisiert eine neue Instanz der <see cref="SeasonWatcher"/> Klasse.
    /// </summary>
    /// <param name="libraryManager">Die Bibliotheksverwaltung.</param>
    /// <param name="taskManager">Die Verwaltung der geplanten Aufgaben.</param>
    /// <param name="logger">Der Logger.</param>
    public SeasonWatcher(ILibraryManager libraryManager, ITaskManager taskManager, ILogger<SeasonWatcher> logger)
    {
        _libraryManager = libraryManager;
        _taskManager = taskManager;
        _logger = logger;
        _timer = new Timer(_ => Fire(), null, Timeout.Infinite, Timeout.Infinite);
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _libraryManager.ItemAdded += OnItemAdded;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        _libraryManager.ItemAdded -= OnItemAdded;
        _timer.Change(Timeout.Infinite, Timeout.Infinite);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public void Dispose() => _timer.Dispose();

    private void OnItemAdded(object? sender, ItemChangeEventArgs e)
    {
        if (e.Item is Season or Series or Movie or BoxSet && !e.Item.IsVirtualItem && JellyPosterPlugin.Instance?.Configuration.AutoNewSeasons != false)
        {
            _timer.Change(Delay, Timeout.InfiniteTimeSpan);
        }
    }

    // Läuft im Timer-Thread: eine Ausnahme darf hier nicht nach außen (würde den Server beenden).
    private void Fire()
    {
        try
        {
            _logger.NewItemsQueued();
            _taskManager.QueueScheduledTask<NewSeasonsTask>();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or ObjectDisposedException)
        {
            _logger.QueueFailed(ex);
        }
    }
}
