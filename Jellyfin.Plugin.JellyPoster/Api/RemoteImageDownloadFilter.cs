using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellyPoster.Api;

/// <summary>
/// Übernimmt im Dialog „Bilder bearbeiten“ gewählte ThePosterDB-Bilder im Server selbst. Jellyfin lädt ein gewähltes Bild sonst
/// mit seinem HTTP-Client von der Bild-Adresse – die ist für den Browser relativ (Vorschau) und vom Server aus oft gar nicht
/// erreichbar (eigene Adresse hinter Docker oder Reverse Proxy). Der Filter erkennt signierte Links des Plugins, lädt das Original
/// über die ThePosterDB-Sitzung und speichert es wie Jellyfin selbst; alle anderen Bilder laufen unverändert weiter.
/// </summary>
public sealed class RemoteImageDownloadFilter : IAsyncActionFilter
{
    private readonly ImageLinks _links;
    private readonly ILibraryManager _libraryManager;
    private readonly IProviderManager _providerManager;
    private readonly ILogger<RemoteImageDownloadFilter> _logger;

    /// <summary>
    /// Initialisiert eine neue Instanz der <see cref="RemoteImageDownloadFilter"/> Klasse.
    /// </summary>
    /// <param name="links">Die signierten Links auf die Originale.</param>
    /// <param name="libraryManager">Die Bibliotheksverwaltung.</param>
    /// <param name="providerManager">Die Anbieterverwaltung (speichert Bilder).</param>
    /// <param name="logger">Der Logger.</param>
    public RemoteImageDownloadFilter(ImageLinks links, ILibraryManager libraryManager, IProviderManager providerManager, ILogger<RemoteImageDownloadFilter> logger)
    {
        _links = links;
        _libraryManager = libraryManager;
        _providerManager = providerManager;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        if (context.ActionDescriptor is not ControllerActionDescriptor { ControllerName: "RemoteImage", ActionName: "DownloadRemoteImage" }
            || !context.ActionArguments.TryGetValue("imageUrl", out var u) || u is not string url
            || !url.Contains("/JellyPoster/Bild/Original?", StringComparison.Ordinal)
            || !context.ActionArguments.TryGetValue("itemId", out var i) || i is not Guid itemId
            || !context.ActionArguments.TryGetValue("type", out var t) || t is not ImageType type)
        {
            await next().ConfigureAwait(false);
            return;
        }

        if (!ImageLink.TryParse(url, out var link, out var sig) || !_links.Verify(link!, sig))
        {
            _logger.ImageLinkRejected(LogLevel.Warning);
            context.Result = new StatusCodeResult(403);
            return;
        }

        var item = _libraryManager.GetItemById(itemId);
        if (item is null)
        {
            context.Result = new NotFoundResult();
            return;
        }

        var ct = context.HttpContext.RequestAborted;
        try
        {
            // Der Link kann vom übergeordneten Element stammen (Dialog „Bilder des übergeordneten Elements zeigen“): gespeichert und
            // vorgemerkt wird für das Element, das Jellyfin nennt.
            var data = await _links.DownloadAsync(link!, item.Id, ct).ConfigureAwait(false);
            using var stream = new MemoryStream(data, false);
            await _providerManager.SaveImage(item, stream, ImageTools.MimeType(data), type, null, ct).ConfigureAwait(false);
            await item.UpdateToRepositoryAsync(ItemUpdateType.ImageUpdate, ct).ConfigureAwait(false);
            context.Result = new NoContentResult();
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException)
        {
            _logger.ProviderDownloadFailed(ex, link!.PosterId);
            context.Result = new StatusCodeResult(502);
        }
    }
}
