using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Merkt die Herkunft, wenn ein Poster über den Bildanbieter „ThePosterDB“ gesetzt wurde (Dialog „Bilder bearbeiten“ oder
/// automatische Aktualisierung): Ersteller, Set und Fingerabdruck – damit Bibliothek, Vorschläge und Staffel-Automatik es kennen.
/// </summary>
public sealed class ImageChoiceWatcher : IHostedService
{
    private readonly ILibraryManager _libraryManager;
    private readonly ImageLinks _links;
    private readonly PosterService _svc;
    private readonly ILogger<ImageChoiceWatcher> _logger;

    /// <summary>
    /// Initialisiert eine neue Instanz der <see cref="ImageChoiceWatcher"/> Klasse.
    /// </summary>
    /// <param name="libraryManager">Die Bibliotheksverwaltung.</param>
    /// <param name="links">Die signierten Links (mit den eben geladenen Originalen).</param>
    /// <param name="svc">Der Poster-Dienst.</param>
    /// <param name="logger">Der Logger.</param>
    public ImageChoiceWatcher(ILibraryManager libraryManager, ImageLinks links, PosterService svc, ILogger<ImageChoiceWatcher> logger)
    {
        _libraryManager = libraryManager;
        _links = links;
        _svc = svc;
        _logger = logger;
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _libraryManager.ItemUpdated += OnItemUpdated;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        _libraryManager.ItemUpdated -= OnItemUpdated;
        return Task.CompletedTask;
    }

    private void OnItemUpdated(object? sender, ItemChangeEventArgs e)
    {
        if (!e.UpdateReason.HasFlag(ItemUpdateType.ImageUpdate) || _links.TakePending(e.Item.Id) is not PendingImage p)
        {
            return;
        }

        var c = p.Card;
        var setTitle = c.SetId is null ? null : TpdbClient.CachedSet(c.SetId)?.Title;
        _svc.Remember(e.Item, c.Uploader, $"{setTitle ?? "ThePosterDB"} – {c.Uploader}", c.SetId is null ? "tpdb-poster:" + c.PosterId : "tpdb:" + c.SetId, c.Title);
        _logger.DialogChoiceRemembered(c.Title, c.Uploader, e.Item.Name);
    }
}
