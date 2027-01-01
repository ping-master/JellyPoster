using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Alle Log-Meldungen des Plugins (bewusst fest englisch, unabhängig von der Anzeigesprache – so lassen sie sich in
/// Foren und Issues teilen) als vorab erzeugte Methoden (LoggerMessage-Quellgenerator, wie von Microsoft für
/// performantes Logging empfohlen): Platzhalter werden nur ausgewertet, wenn die Stufe aktiv ist.
/// </summary>
internal static partial class Log
{
    /// <summary>Ein Poster aus einem Set konnte nicht geladen oder gesetzt werden.</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="ex">Ursache.</param>
    /// <param name="poster">Titel des Posters.</param>
    /// <param name="set">Set-ID.</param>
    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "JellyPoster: {Poster} from set {Set} not applied")]
    internal static partial void SetPosterFailed(this ILogger logger, Exception ex, string poster, string set);

    /// <summary>Poster aus einem Set wurden auf eine Gruppe gesetzt.</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="ok">Anzahl gesetzter Poster.</param>
    /// <param name="set">Set-Titel.</param>
    /// <param name="uploader">Ersteller.</param>
    /// <param name="name">Name der Gruppe.</param>
    /// <param name="errors">Anzahl Fehler.</param>
    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "JellyPoster: applied {Ok} posters from \"{Set}\" by {Uploader} to {Name}, {Errors} errors")]
    internal static partial void SetApplied(this ILogger logger, int ok, string set, string? uploader, string name, int errors);

    /// <summary>Ein einzelnes Poster wurde gesetzt.</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="poster">Titel des Posters.</param>
    /// <param name="uploader">Ersteller.</param>
    /// <param name="name">Name des Elements.</param>
    [LoggerMessage(EventId = 3, Level = LogLevel.Information, Message = "JellyPoster: applied single poster {Poster} by {Uploader} to {Name}")]
    internal static partial void SingleApplied(this ILogger logger, string poster, string? uploader, string name);

    /// <summary>Ein gemerktes Set wurde vergessen.</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="set">Set-ID.</param>
    [LoggerMessage(EventId = 4, Level = LogLevel.Information, Message = "JellyPoster: forgot set {Set}")]
    internal static partial void SetForgotten(this ILogger logger, string set);

    /// <summary>Ein Set wurde gemerkt.</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="title">Set-Titel.</param>
    /// <param name="set">Set-ID.</param>
    /// <param name="uploader">Ersteller.</param>
    [LoggerMessage(EventId = 5, Level = LogLevel.Information, Message = "JellyPoster: remembered set \"{Title}\" ({Set}) by {Uploader}")]
    internal static partial void SetRemembered(this ILogger logger, string title, string set, string? uploader);

    /// <summary>Ein Abruf bei ThePosterDB ist fehlgeschlagen.</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="ex">Ursache.</param>
    [LoggerMessage(EventId = 6, Level = LogLevel.Warning, Message = "JellyPoster: ThePosterDB request failed")]
    internal static partial void TpdbRequestFailed(this ILogger logger, Exception ex);

    /// <summary>Der ThePosterDB-Titel einer Serie war nicht abrufbar (Staffeln eines Sets bleiben offen).</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="name">Serie.</param>
    /// <param name="reason">Fehlermeldung.</param>
    /// <param name="set">Set-ID.</param>
    [LoggerMessage(EventId = 7, Level = LogLevel.Information, Message = "JellyPoster: ThePosterDB title for {Name} not available ({Reason}) – seasons from set {Set} stay open")]
    internal static partial void SeriesTitleUnavailable(this ILogger logger, string name, string reason, string set);

    /// <summary>Ein gemerktes Set war nicht abrufbar.</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="set">Set-ID.</param>
    /// <param name="reason">Fehlermeldung.</param>
    [LoggerMessage(EventId = 8, Level = LogLevel.Warning, Message = "JellyPoster: remembered set {Set} not available: {Reason}")]
    internal static partial void RememberedSetUnavailable(this ILogger logger, string set, string reason);

    /// <summary>Ein neuer Titel aus einem gemerkten Set wurde übersprungen.</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="name">Titel.</param>
    /// <param name="set">Set-Titel.</param>
    /// <param name="why">Grund.</param>
    [LoggerMessage(EventId = 9, Level = LogLevel.Information, Message = "JellyPoster: skipped {Name} from remembered set \"{Set}\" ({Why})")]
    internal static partial void RememberedSkipped(this ILogger logger, string name, string set, string why);

    /// <summary>Ein neuer Titel hat Poster aus einem gemerkten Set bekommen.</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="name">Titel.</param>
    /// <param name="ok">Anzahl gesetzter Poster.</param>
    /// <param name="set">Set-Titel.</param>
    /// <param name="uploader">Ersteller.</param>
    /// <param name="errors">Anzahl Fehler.</param>
    [LoggerMessage(EventId = 10, Level = LogLevel.Information, Message = "JellyPoster: {Name} gets {Ok} posters from remembered set \"{Set}\" by {Uploader}, {Errors} errors")]
    internal static partial void RememberedApplied(this ILogger logger, string name, int ok, string set, string? uploader, int errors);

    /// <summary>Ein Poster konnte nicht auf die Sicherung zurückgesetzt werden.</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="ex">Ursache.</param>
    /// <param name="item">Element.</param>
    [LoggerMessage(EventId = 11, Level = LogLevel.Error, Message = "JellyPoster: poster of {Item} not restored")]
    internal static partial void UndoFailed(this ILogger logger, Exception ex, Guid item);

    /// <summary>Das Anmeldeformular von ThePosterDB hatte kein Formular-Token.</summary>
    /// <param name="logger">Logger.</param>
    [LoggerMessage(EventId = 12, Level = LogLevel.Warning, Message = "ThePosterDB: login form without _token")]
    internal static partial void LoginFormWithoutToken(this ILogger logger);

    /// <summary>Anmeldung bei ThePosterDB erfolgreich (ohne Kontonamen: oft die E-Mail-Adresse, und Logs werden in Issues geteilt).</summary>
    /// <param name="logger">Logger.</param>
    [LoggerMessage(EventId = 13, Level = LogLevel.Information, Message = "ThePosterDB: signed in")]
    internal static partial void LoggedIn(this ILogger logger);

    /// <summary>Anmeldung bei ThePosterDB fehlgeschlagen (ohne die Eingabe – dort steht mitunter versehentlich das Passwort).</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="code">HTTP-Status.</param>
    /// <param name="path">Ziel der letzten Umleitung.</param>
    [LoggerMessage(EventId = 14, Level = LogLevel.Warning, Message = "ThePosterDB: sign-in failed (HTTP {Code}, target {Path})")]
    internal static partial void LoginFailed(this ILogger logger, int code, string? path);

    /// <summary>Die ID-Suche gibt es nur mit TPDb Pro.</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="reason">Fehlermeldung.</param>
    [LoggerMessage(EventId = 15, Level = LogLevel.Information, Message = "ThePosterDB: search by ID not available ({Reason}) – it requires TPDb Pro, searching by name")]
    internal static partial void IdSearchUnavailable(this ILogger logger, string reason);

    /// <summary>Ein Poster wurde von ThePosterDB geladen.</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="id">Poster-ID.</param>
    /// <param name="title">Titel.</param>
    /// <param name="kilobytes">Größe in KB.</param>
    [LoggerMessage(EventId = 16, Level = LogLevel.Information, Message = "ThePosterDB: loaded poster {Id} ({Title}), {Kilobytes} KB")]
    internal static partial void PosterDownloaded(this ILogger logger, string id, string title, int kilobytes);

    /// <summary>ThePosterDB hat ein Herz nicht angenommen.</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="id">Poster-ID.</param>
    /// <param name="code">HTTP-Status.</param>
    [LoggerMessage(EventId = 17, Level = LogLevel.Warning, Message = "ThePosterDB: like for poster {Id} not accepted (HTTP {Code})")]
    internal static partial void LikeRejected(this ILogger logger, string id, int code);

    /// <summary>Herz gesetzt oder entfernt.</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="id">Poster-ID.</param>
    /// <param name="liked">Neuer Zustand.</param>
    [LoggerMessage(EventId = 18, Level = LogLevel.Information, Message = "ThePosterDB: poster {Id} liked: {Liked}")]
    internal static partial void LikeToggled(this ILogger logger, string id, bool liked);

    /// <summary>Die ThePosterDB-Sitzung ist abgelaufen.</summary>
    /// <param name="logger">Logger.</param>
    [LoggerMessage(EventId = 19, Level = LogLevel.Information, Message = "ThePosterDB: session expired")]
    internal static partial void SessionExpired(this ILogger logger);

    /// <summary>Die gespeicherte Sitzung war nicht lesbar.</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="ex">Ursache.</param>
    [LoggerMessage(EventId = 20, Level = LogLevel.Warning, Message = "ThePosterDB: stored session not readable")]
    internal static partial void StoredSessionUnreadable(this ILogger logger, Exception ex);

    /// <summary>Ein Vorschaubild konnte nicht geladen werden.</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="ex">Ursache.</param>
    /// <param name="url">Adresse.</param>
    [LoggerMessage(EventId = 21, Level = LogLevel.Debug, Message = "ThePosterDB: preview {Url} not loaded")]
    internal static partial void PreviewFailed(this ILogger logger, Exception ex, string url);

    /// <summary>Neue Elemente in der Bibliothek – die Aufgabe wurde angestoßen.</summary>
    /// <param name="logger">Logger.</param>
    [LoggerMessage(EventId = 22, Level = LogLevel.Information, Message = "JellyPoster: new items in the library – checking season posters")]
    internal static partial void NewItemsQueued(this ILogger logger);

    /// <summary>Die Aufgabe konnte nicht angestoßen werden.</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="ex">Ursache.</param>
    [LoggerMessage(EventId = 23, Level = LogLevel.Warning, Message = "JellyPoster: task could not be started")]
    internal static partial void QueueFailed(this ILogger logger, Exception ex);

    /// <summary>Die Automatik ist ausgeschaltet.</summary>
    /// <param name="logger">Logger.</param>
    [LoggerMessage(EventId = 24, Level = LogLevel.Information, Message = "JellyPoster: automatic season posters are turned off")]
    internal static partial void AutoDisabled(this ILogger logger);

    /// <summary>Es gibt Lücken, ThePosterDB ist aber nicht angemeldet.</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="count">Anzahl Serien/Sammlungen mit Lücken.</param>
    [LoggerMessage(EventId = 25, Level = LogLevel.Information, Message = "JellyPoster: {Count} shows/collections have gaps, but ThePosterDB is not signed in")]
    internal static partial void GapsButNotLoggedIn(this ILogger logger, int count);

    /// <summary>Der Abgleich einer Gruppe mit ThePosterDB ist fehlgeschlagen.</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="ex">Ursache.</param>
    /// <param name="name">Gruppe.</param>
    [LoggerMessage(EventId = 26, Level = LogLevel.Warning, Message = "JellyPoster: ThePosterDB check for {Name} failed")]
    internal static partial void GapLookupFailed(this ILogger logger, Exception ex, string name);

    /// <summary>Gemerkte Sets wurden nicht geprüft (nicht angemeldet).</summary>
    /// <param name="logger">Logger.</param>
    [LoggerMessage(EventId = 27, Level = LogLevel.Information, Message = "JellyPoster: remembered sets not checked – ThePosterDB is not signed in")]
    internal static partial void RememberedNotChecked(this ILogger logger);

    /// <summary>Die Prüfung der gemerkten Sets brach ab.</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="ex">Ursache.</param>
    [LoggerMessage(EventId = 28, Level = LogLevel.Warning, Message = "JellyPoster: remembered sets not fully checked")]
    internal static partial void RememberedCheckFailed(this ILogger logger, Exception ex);

    /// <summary>Ergebnis eines Automatik-Laufs.</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="applied">Anzahl gesetzter Poster.</param>
    [LoggerMessage(EventId = 29, Level = LogLevel.Information, Message = "JellyPoster: applied {Applied} missing posters from ThePosterDB")]
    internal static partial void MissingApplied(this ILogger logger, int applied);

    /// <summary>Eine Staffel wurde übersprungen, weil ThePosterDB anders zählt.</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="name">Serie.</param>
    /// <param name="label">Staffel.</param>
    [LoggerMessage(EventId = 30, Level = LogLevel.Information, Message = "JellyPoster: {Name} – {Label} skipped, ThePosterDB counts the seasons differently (map seasons in the plugin)")]
    internal static partial void SeasonSkippedMismatch(this ILogger logger, string name, string label);

    /// <summary>Die Automatik hat ein fehlendes Poster gesetzt.</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="name">Gruppe.</param>
    /// <param name="label">Element.</param>
    /// <param name="poster">Titel des Posters.</param>
    /// <param name="uploader">Ersteller.</param>
    [LoggerMessage(EventId = 31, Level = LogLevel.Information, Message = "JellyPoster: {Name} – {Label} gets poster {Poster} by {Uploader} (ThePosterDB)")]
    internal static partial void GapPosterApplied(this ILogger logger, string name, string label, string poster, string? uploader);

    /// <summary>Die Automatik konnte ein Poster nicht setzen.</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="ex">Ursache.</param>
    /// <param name="name">Gruppe.</param>
    /// <param name="label">Element.</param>
    [LoggerMessage(EventId = 32, Level = LogLevel.Error, Message = "JellyPoster: {Name} – {Label} not applied")]
    internal static partial void GapPosterFailed(this ILogger logger, Exception ex, string name, string label);

    /// <summary>Der Browser hat eine Anfrage abgebrochen (Ansicht verlassen) – kein Fehler.</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="path">Pfad der Anfrage.</param>
    [LoggerMessage(EventId = 33, Level = LogLevel.Debug, Message = "JellyPoster: request {Path} cancelled by the browser")]
    internal static partial void RequestAborted(this ILogger logger, string path);

    /// <summary>Ein signierter Bild-Link war ungültig oder abgelaufen (ohne Anmeldung nur Debug – sonst ließe sich das Log von außen fluten).</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="level">Stufe.</param>
    [LoggerMessage(EventId = 34, Message = "JellyPoster: rejected invalid or expired image link")]
    internal static partial void ImageLinkRejected(this ILogger logger, LogLevel level);

    /// <summary>Ein Original für den Bildanbieter konnte nicht geladen werden.</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="ex">Ursache.</param>
    /// <param name="poster">Poster-ID.</param>
    [LoggerMessage(EventId = 35, Level = LogLevel.Warning, Message = "JellyPoster: original {Poster} for the image provider not loaded")]
    internal static partial void ProviderDownloadFailed(this ILogger logger, Exception ex, string poster);

    /// <summary>Der Bildanbieter konnte keine Poster liefern.</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="ex">Ursache.</param>
    /// <param name="name">Name des Elements.</param>
    [LoggerMessage(EventId = 36, Level = LogLevel.Warning, Message = "JellyPoster: image provider – no posters for {Name}")]
    internal static partial void ProviderImagesFailed(this ILogger logger, Exception ex, string name);

    /// <summary>Ein im Dialog „Bilder bearbeiten“ gewähltes ThePosterDB-Poster wurde als Set-Poster gemerkt.</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="poster">Titel des Posters.</param>
    /// <param name="uploader">Ersteller.</param>
    /// <param name="name">Name des Elements.</param>
    [LoggerMessage(EventId = 37, Level = LogLevel.Information, Message = "JellyPoster: applied {Poster} by {Uploader} to {Name} via \"Edit images\" – origin remembered")]
    internal static partial void DialogChoiceRemembered(this ILogger logger, string poster, string? uploader, string name);

    /// <summary>Die automatische Aktualisierung wollte ein ThePosterDB-Poster laden, das ist aber abgeschaltet.</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="poster">Poster-ID.</param>
    [LoggerMessage(EventId = 38, Level = LogLevel.Debug, Message = "JellyPoster: image provider disabled during automatic refresh – {Poster} not loaded")]
    internal static partial void ProviderAutomaticOff(this ILogger logger, string poster);

    /// <summary>Ein Hintergrundauftrag (Reihe oder Set für die ganze Bibliothek) wurde angelegt.</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="title">Titel des Auftrags.</param>
    /// <param name="steps">Anzahl Titel.</param>
    [LoggerMessage(EventId = 39, Level = LogLevel.Information, Message = "JellyPoster: job \"{Title}\" started with {Steps} titles")]
    internal static partial void JobStarted(this ILogger logger, string title, int steps);

    /// <summary>Ein Hintergrundauftrag ist fertig.</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="title">Titel des Auftrags.</param>
    /// <param name="state">Endzustand.</param>
    /// <param name="ok">Anzahl gesetzter Poster.</param>
    /// <param name="errors">Anzahl Fehler.</param>
    [LoggerMessage(EventId = 40, Level = LogLevel.Information, Message = "JellyPoster: job \"{Title}\" {State}: {Ok} posters applied, {Errors} errors")]
    internal static partial void JobFinished(this ILogger logger, string title, string state, int ok, int errors);

    /// <summary>Ein Titel eines Hintergrundauftrags konnte nicht gesetzt werden.</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="ex">Ursache.</param>
    /// <param name="label">Titel.</param>
    /// <param name="job">Titel des Auftrags.</param>
    [LoggerMessage(EventId = 41, Level = LogLevel.Warning, Message = "JellyPoster: {Label} not applied in job \"{Job}\"")]
    internal static partial void JobStepFailed(this ILogger logger, Exception ex, string label, string job);

    /// <summary>Ein Hintergrundauftrag ist mit einem unerwarteten Fehler abgebrochen.</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="ex">Ursache.</param>
    /// <param name="job">Titel des Auftrags.</param>
    [LoggerMessage(EventId = 42, Level = LogLevel.Error, Message = "JellyPoster: job \"{Job}\" aborted unexpectedly")]
    internal static partial void JobCrashed(this ILogger logger, Exception ex, string job);

    /// <summary>ThePosterDB hat mit 429 („zu viele Anfragen“) geantwortet.</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="seconds">Pause in Sekunden.</param>
    /// <param name="retry">Ein Wert, der angibt, ob danach noch einmal versucht wird.</param>
    [LoggerMessage(EventId = 43, Level = LogLevel.Warning, Message = "ThePosterDB is throttling (HTTP 429): pausing {Seconds} s, then retrying: {Retry}")]
    internal static partial void TpdbThrottled(this ILogger logger, int seconds, bool retry);

    /// <summary>ThePosterDB meldet ein aufgebrauchtes Kontingent – die nächsten Anfragen warten.</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="seconds">Pause in Sekunden.</param>
    [LoggerMessage(EventId = 44, Level = LogLevel.Information, Message = "ThePosterDB: quota used up, pausing {Seconds} s before the next request")]
    internal static partial void TpdbQuotaPause(this ILogger logger, int seconds);

    /// <summary>Ein Set wurde als ZIP geladen (ein Download statt vieler einzelner).</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="set">Set-ID.</param>
    /// <param name="entries">Zahl der Bilder im ZIP.</param>
    /// <param name="megabytes">Größe in MB.</param>
    [LoggerMessage(EventId = 45, Level = LogLevel.Information, Message = "ThePosterDB: loaded set {Set} as ZIP, {Entries} images, {Megabytes} MB")]
    internal static partial void SetZipLoaded(this ILogger logger, string set, int entries, long megabytes);

    /// <summary>Das ZIP eines Sets ließ sich nicht laden oder lesen – die Poster werden einzeln geladen.</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="ex">Ursache.</param>
    /// <param name="set">Set-ID.</param>
    [LoggerMessage(EventId = 46, Level = LogLevel.Warning, Message = "ThePosterDB: ZIP of set {Set} not usable – loading posters one by one")]
    internal static partial void SetZipUnavailable(this ILogger logger, Exception ex, string set);

    /// <summary>Ein Poster fehlt im ZIP seines Sets (oder ist nicht eindeutig) – es wird einzeln geladen.</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="poster">Titel des Posters.</param>
    /// <param name="set">Set-ID.</param>
    [LoggerMessage(EventId = 47, Level = LogLevel.Information, Message = "ThePosterDB: {Poster} not unique in the ZIP of set {Set} – loading it separately")]
    internal static partial void SetZipEntryMissing(this ILogger logger, string poster, string set);

    /// <summary>Ein Poster wurde aus dem ZIP seines Sets genommen.</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="poster">Titel des Posters.</param>
    /// <param name="set">Set-ID.</param>
    /// <param name="kilobytes">Größe in KB.</param>
    [LoggerMessage(EventId = 48, Level = LogLevel.Debug, Message = "ThePosterDB: {Poster} from the ZIP of set {Set}, {Kilobytes} KB")]
    internal static partial void PosterFromZip(this ILogger logger, string poster, string set, int kilobytes);

    /// <summary>Die Browser-Kennung aus den Einstellungen ist kein gültiger User-Agent – es gilt die Vorgabe.</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="userAgent">Die eingetragene Kennung.</param>
    [LoggerMessage(EventId = 49, Level = LogLevel.Warning, Message = "JellyPoster: the user agent in the settings is not valid (\"{UserAgent}\") – using the default one")]
    internal static partial void UserAgentInvalid(this ILogger logger, string userAgent);

    /// <summary>Eine Zustandsdatei war nicht lesbar und wurde beiseitegelegt.</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="ex">Ursache.</param>
    /// <param name="file">Datei.</param>
    /// <param name="aside">Neuer Name der kaputten Datei.</param>
    [LoggerMessage(EventId = 50, Level = LogLevel.Warning, Message = "JellyPoster: {File} is not readable and was kept as {Aside}")]
    internal static partial void StateFileBroken(this ILogger logger, Exception ex, string file, string aside);

    /// <summary>Eine Zustandsdatei wurde aus ihrer Sicherung gelesen.</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="file">Datei.</param>
    [LoggerMessage(EventId = 51, Level = LogLevel.Warning, Message = "JellyPoster: {File} restored from its backup (.bak)")]
    internal static partial void StateFileRestored(this ILogger logger, string file);

    /// <summary>Die Caches wurden aufgeräumt.</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="files">Anzahl gelöschter Dateien.</param>
    /// <param name="megabytes">Freigegebener Platz in MB.</param>
    /// <param name="left">Größe des Vorschau-Caches danach in MB.</param>
    [LoggerMessage(EventId = 52, Level = LogLevel.Information, Message = "JellyPoster: cache cleanup removed {Files} files ({Megabytes} MB), preview cache now {Left} MB")]
    internal static partial void CacheCleaned(this ILogger logger, int files, long megabytes, long left);
}
