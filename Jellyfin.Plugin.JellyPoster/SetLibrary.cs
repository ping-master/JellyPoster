using System.Globalization;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Ein Set für die ganze Bibliothek: Große Sets (Marvel, Studio Ghibli, Pixar …) haben Poster für viele Titel. Hier wird jedes
/// Poster über den Bibliotheksabgleich (Name + Jahr, Aliase) seinem Titel zugeordnet – Filme, Serien samt Staffeln, Sammlungsposter.
/// Gemerkte Sets versorgen später neue Titel automatisch (NewSeasonsTask).
/// </summary>
public sealed class SetLibrary
{
    private readonly PosterService _svc;
    private readonly Origins _origins;
    private readonly TpdbClient _tpdb;
    private readonly TitleChoices _choices;
    private readonly SeasonMaps _maps;
    private readonly IgnoreList _ignore;
    private readonly RememberedSets _remembered;
    private readonly SetArchives _archives;
    private readonly ILogger<SetLibrary> _logger;

    /// <summary>
    /// Initialisiert eine neue Instanz der <see cref="SetLibrary"/> Klasse.
    /// </summary>
    /// <param name="svc">Der Poster-Dienst.</param>
    /// <param name="origins">Die Herkunft der Poster.</param>
    /// <param name="tpdb">Der ThePosterDB-Zugang.</param>
    /// <param name="choices">Die von Hand gewählten Titel.</param>
    /// <param name="maps">Die gespeicherten Staffel-Zuordnungen.</param>
    /// <param name="ignore">Die ausgeblendeten Elemente.</param>
    /// <param name="remembered">Die gemerkten Sets.</param>
    /// <param name="archives">Die Set-ZIPs.</param>
    /// <param name="logger">Der Logger.</param>
    public SetLibrary(PosterService svc, Origins origins, TpdbClient tpdb, TitleChoices choices, SeasonMaps maps, IgnoreList ignore, RememberedSets remembered, SetArchives archives, ILogger<SetLibrary> logger)
    {
        _svc = svc;
        _origins = origins;
        _tpdb = tpdb;
        _choices = choices;
        _maps = maps;
        _ignore = ignore;
        _remembered = remembered;
        _archives = archives;
        _logger = logger;
    }

    /// <summary>
    /// Holt die gemerkten Sets.
    /// </summary>
    internal RememberedSets Remembered => _remembered;

    /// <summary>
    /// Bestimmt die Titel der Bibliothek (Film, Serie, Sammlung), für die das Set mindestens ein Poster hat – ohne Abruf.
    /// </summary>
    /// <param name="set">Das Set.</param>
    /// <returns>Die Titel.</returns>
    internal List<BaseItem> GroupItems(TpdbSet set)
    {
        var result = new Dictionary<Guid, BaseItem>();
        foreach (var c in set.Posters)
        {
            var r = _svc.Matcher.Match(c.Title.Trim() + ".jpg");
            if (r.Group is Movie or Series or BoxSet && !r.YearMismatch)
            {
                result.TryAdd(r.Group.Id, r.Group);
            }
        }

        return result.Values.ToList();
    }

    /// <summary>
    /// Zeilen je Titel. Serien brauchen ihren ThePosterDB-Titel (für die Staffel-Zählung, gecachte Titelseite); Filme und
    /// Sammlungen gehen nur über den Abgleich. „Schon gleich“: Herkunft (Set-ID + Dateiname), sonst Bildvergleich – nur wo das
    /// jetzige Poster schon vom Set-Ersteller stammt.
    /// </summary>
    /// <param name="set">Das Set.</param>
    /// <param name="exclude">Auszulassende Element-IDs.</param>
    /// <param name="include">Nur Titel, für die das zutrifft; <c>null</c> = alle.</param>
    /// <param name="ct">Das Abbruch-Token.</param>
    /// <returns>Die Zeilen, Vorschläge zuerst.</returns>
    internal async Task<List<SetLibraryRow>> RowsAsync(TpdbSet set, ICollection<Guid>? exclude, Func<BaseItem, bool>? include, CancellationToken ct)
    {
        var s = _tpdb.Session;
        var uploader = set.Uploader ?? set.Posters.FirstOrDefault()?.Uploader;
        var rows = new List<SetLibraryRow>();
        foreach (var item in GroupItems(set))
        {
            ct.ThrowIfCancellationRequested();
            if ((exclude is not null && exclude.Contains(item.Id)) || (include is not null && !include(item)) || _origins.For(item) is not PosterGroup g)
            {
                continue;
            }

            string? titleId = null, name = null, year = null;
            var check = SeasonCheck.None;
            var unknown = false;
            if (g.Item is Series)
            {
                try
                {
                    titleId = (await TpdbFinder.ResolveAsync(s, g.Item, ct, _choices.Get(g.Item.Id)).ConfigureAwait(false)).Chosen?.Id;
                    if (titleId is not null)
                    {
                        var p = await s.TitlePageAsync(titleId, 1, null, ct, "Likes").ConfigureAwait(false);
                        (name, year, check) = (p.Name, p.Year, SeasonCheck.For(g, p, titleId, _maps));
                    }
                }
                catch (HttpRequestException ex)
                {
                    _logger.SeriesTitleUnavailable(g.Item.Name, ex.Message, set.Id);
                    titleId = null;
                }

                if (titleId is null)
                {
                    // Ohne Titelseite keine sichere Staffel-Zählung: nur das Serienposter.
                    unknown = true;
                    check = new SeasonCheck { Usable = false, Mismatch = true };
                }
            }

            var onlyMain = g.Item is BoxSet;
            var targets = onlyMain ? g.Members.Take(1).ToList() : g.Members;
            var ids = targets.Select(m => m.Item.Id).ToHashSet();
            var map = SetMapper.Map(set.Posters, g, name, year, _svc.Matcher, check).Where(kv => ids.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
            if (map.Count == 0)
            {
                continue;
            }

            var row = new SetLibraryRow
            {
                Group = g,
                OnlyMain = onlyMain,
                TitleId = titleId,
                Check = check,
                SeasonsUnknown = unknown,
                Ignored = _ignore.Contains(g.Item.Id),
                Targets = targets,
                Map = map,
            };
            foreach (var m in targets.Where(m => map.ContainsKey(m.Item.Id)))
            {
                if (await SameAsync(m, set, map[m.Item.Id], uploader, ct).ConfigureAwait(false))
                {
                    row.Same.Add(m.Item.Id);
                }
            }

            rows.Add(row);
        }

        ImageTools.SaveSignatures();
        return rows.OrderByDescending(r => r.Suggested(uploader)).ThenBy(r => r.Group.Item.SortName ?? r.Group.Item.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Lädt die Poster einer Zeile (wie der Klick auf „Download“) und setzt sie.
    /// </summary>
    /// <param name="s">Die ThePosterDB-Sitzung.</param>
    /// <param name="set">Das Set.</param>
    /// <param name="row">Die Zeile.</param>
    /// <param name="members">Die Elemente, die ihr Poster bekommen.</param>
    /// <param name="ct">Das Abbruch-Token.</param>
    /// <returns>Zahl der gesetzten Poster und Fehler je Element.</returns>
    internal async Task<(int Ok, List<(string Label, string Message)> Errors)> ApplyAsync(TpdbSession s, TpdbSet set, SetLibraryRow row, IEnumerable<PosterMember> members, CancellationToken ct)
    {
        var uploader = set.Uploader ?? set.Posters.FirstOrDefault()?.Uploader;
        var todo = members.Where(m => row.Map.ContainsKey(m.Item.Id)).OrderBy(m => row.Map[m.Item.Id].Page).ToList();
        var source = new SetPosterSource(_archives, s, set, SetArchives.Plan(set, todo.Select(m => row.Map[m.Item.Id].PosterId)), _logger);
        var ok = 0;
        var errors = new List<(string, string)>();
        foreach (var m in todo)
        {
            var card = row.Map[m.Item.Id];
            try
            {
                var data = await source.GetAsync(card, ct).ConfigureAwait(false);
                await _svc.ApplyBytesAsync(m.Item, data, uploader, $"{set.Title} – {uploader}", "tpdb:" + set.Id, card.Title, ct).ConfigureAwait(false);
                m.Covered = true;
                m.Creator = uploader;
                ok++;
            }
            catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or InvalidDataException or IOException)
            {
                _logger.SetPosterFailed(ex, card.Title, set.Id);
                errors.Add((m.Label, ex.Message));
                if (s.LoggedInAs is null)
                {
                    break;   // Sitzung abgelaufen
                }
            }
        }

        return (ok, errors);
    }

    /// <summary>
    /// Automatik für gemerkte Sets: Titel, die nach dem Merken in die Bibliothek kamen und noch kein Set-Poster haben, bekommen
    /// ihre Poster aus dem Set – nur wenn das Set den Titel ganz abdeckt und kein anderer Ersteller drin ist. Der Set-Aufbau kommt
    /// aus dem Cache (wöchentlich neu, so tauchen auch später ergänzte Poster auf).
    /// </summary>
    /// <param name="s">Die ThePosterDB-Sitzung.</param>
    /// <param name="ct">Das Abbruch-Token.</param>
    /// <returns>Zahl der gesetzten Poster.</returns>
    internal async Task<int> AutoAsync(TpdbSession s, CancellationToken ct)
    {
        var applied = 0;
        foreach (var (setId, mem) in _remembered.All())
        {
            ct.ThrowIfCancellationRequested();
            TpdbSet set;
            try
            {
                set = await _tpdb.SetStructureAsync(setId, ct).ConfigureAwait(false);
            }
            catch (HttpRequestException ex)
            {
                _logger.RememberedSetUnavailable(setId, ex.Message);
                continue;
            }

            // Nur neue Titel ohne Set-Poster (auch keine ersetzten) – Abrufe (Titelseiten der Serien) nur für diese.
            bool IsNew(BaseItem item) => item.DateCreated > mem.Since && _origins.For(item) is PosterGroup g && g.CoveredCount == 0 && !g.Members.Any(m => m.Replaced);
            var rows = await RowsAsync(set, null, IsNew, ct).ConfigureAwait(false);
            var uploader = set.Uploader ?? set.Posters.FirstOrDefault()?.Uploader;
            var n = 0;
            foreach (var row in rows)
            {
                if (!row.Suggested(uploader))
                {
                    var why = row.Ignored ? "hidden"
                        : row.HasReplaced ? "poster replaced manually"
                        : !row.Complete ? string.Create(CultureInfo.InvariantCulture, $"set covers only {row.Needed.Count - row.Missing.Count} of {row.Needed.Count}")
                        : "nothing to do";
                    _logger.RememberedSkipped(row.Group.Item.Name, set.Title, why);
                    continue;
                }

                var (ok, errors) = await ApplyAsync(s, set, row, row.Todo, ct).ConfigureAwait(false);
                n += ok;
                _logger.RememberedApplied(row.Group.Item.Name, ok, set.Title, uploader, errors.Count);
                if (s.LoggedInAs is null)
                {
                    break;
                }
            }

            _remembered.Set(setId, new RememberedSet
            {
                Title = set.Title,
                Uploader = uploader,
                Since = mem.Since,
                LastRun = DateTime.UtcNow,
                AutoApplied = mem.AutoApplied + n,
            });
            applied += n;
            if (s.LoggedInAs is null)
            {
                break;
            }
        }

        return applied;
    }

    private async Task<bool> SameAsync(PosterMember m, TpdbSet set, TpdbCard card, string? uploader, CancellationToken ct)
    {
        var rec = _svc.CurrentRecord(m.Item);
        if (rec is not null && rec.PackId == "tpdb:" + set.Id && rec.File == card.Title)
        {
            return true;
        }

        if (!m.Covered || !string.Equals(m.Creator, uploader, StringComparison.OrdinalIgnoreCase) || card.Preview is null)
        {
            return false;
        }

        var pv = await _tpdb.PreviewAsync(card.Preview, ct).ConfigureAwait(false);
        return pv is not null && PosterService.LooksSame(m.Item, "tpdb:" + card.PosterId, () => pv);
    }
}
