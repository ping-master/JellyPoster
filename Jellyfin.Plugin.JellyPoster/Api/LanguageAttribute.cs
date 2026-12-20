using Microsoft.AspNetCore.Mvc.Filters;

namespace Jellyfin.Plugin.JellyPoster.Api;

/// <summary>
/// Setzt die Sprache der Antworten (Meldungen, Bezeichnungen) aus dem Parameter <c>lang</c>, den die Plugin-Seite an jede Anfrage
/// hängt (Jellyfins Anzeigesprache des Benutzers). Ohne Parameter gilt die Serversprache.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
internal sealed class LanguageAttribute : ActionFilterAttribute
{
    /// <inheritdoc />
    public override async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        var lang = context.HttpContext.Request.Query["lang"].FirstOrDefault();
        Localizer.Current = string.IsNullOrWhiteSpace(lang) ? null : Localizer.Resolve(lang);
        await next().ConfigureAwait(false);
    }
}
