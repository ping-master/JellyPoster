using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Liefert die Bilddaten der Poster eines Sets: aus dem Set-ZIP, wenn es sich lohnt (<see cref="SetArchives.Plan"/>), sonst – und für
/// alles, was im ZIP fehlt – über den Einzel-Download der Karte.
/// </summary>
internal sealed class SetPosterSource
{
    private readonly SetArchives _archives;
    private readonly TpdbSession _session;
    private readonly TpdbSet _set;
    private readonly IReadOnlySet<string> _zipSets;
    private readonly ILogger _logger;
    private readonly HashSet<int> _freshPages = [];

    /// <summary>
    /// Initialisiert eine neue Instanz der <see cref="SetPosterSource"/> Klasse.
    /// </summary>
    /// <param name="archives">Die Set-ZIPs.</param>
    /// <param name="session">Die ThePosterDB-Sitzung.</param>
    /// <param name="set">Das Set.</param>
    /// <param name="zipSets">Die Sets, deren ZIP geladen wird.</param>
    /// <param name="logger">Der Logger.</param>
    internal SetPosterSource(SetArchives archives, TpdbSession session, TpdbSet set, IReadOnlySet<string> zipSets, ILogger logger)
    {
        _archives = archives;
        _session = session;
        _set = set;
        _zipSets = zipSets;
        _logger = logger;
    }

    /// <summary>
    /// Holt die Bilddaten eines Posters.
    /// </summary>
    /// <param name="card">Die Karte.</param>
    /// <param name="ct">Das Abbruch-Token.</param>
    /// <returns>Die Bilddaten.</returns>
    /// <exception cref="InvalidOperationException">Nicht angemeldet, Poster nicht gefunden oder keine Bilddatei erhalten.</exception>
    /// <exception cref="HttpRequestException">ThePosterDB antwortet mit einem Fehler (auch 429).</exception>
    internal async Task<byte[]> GetAsync(TpdbCard card, CancellationToken ct)
    {
        var page = TpdbSession.SetUrl(_set.Id, card.Page);
        var group = SetArchives.GroupOf(_set, card);
        if (_zipSets.Contains(group))
        {
            // Der Link fürs ZIP steht oben auf der Set-Seite bzw. beim Zusatz-Set, notfalls auf Seite 1.
            var zip = await _archives.GetAsync(_session, new[] { page, TpdbSession.SetUrl(_set.Id) }.Distinct().ToList(), group, ct).ConfigureAwait(false);
            if (zip is not null)
            {
                var data = zip.TryRead(card, _set.Posters.Where(c => SetArchives.GroupOf(_set, c) == group).ToList());
                if (data is not null)
                {
                    _logger.PosterFromZip(card.Title, group, data.Length / 1024);
                    return data;
                }

                _logger.SetZipEntryMissing(card.Title, group);
            }
        }

        var (bytes, _) = await _session.DownloadPosterAsync(page, card.PosterId, ct, !_freshPages.Add(card.Page)).ConfigureAwait(false);
        return bytes;
    }
}
