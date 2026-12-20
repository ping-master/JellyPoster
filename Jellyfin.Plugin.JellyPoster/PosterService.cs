using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Gemeinsame Logik für Oberfläche und geplante Aufgabe: vergleichen, setzen, zurücksetzen.
/// </summary>
public sealed class PosterService
{
    private static readonly SemaphoreSlim ApplyLock = new(1, 1);

    private readonly Matcher _matcher;
    private readonly AppliedState _state;
    private readonly ILibraryManager _libraryManager;
    private readonly IProviderManager _providerManager;
    private readonly IImageProcessor _imageProcessor;

    /// <summary>
    /// Initialisiert eine neue Instanz der <see cref="PosterService"/> Klasse.
    /// </summary>
    /// <param name="matcher">Die Zuordnung von Titeln zu Elementen.</param>
    /// <param name="state">Die gemerkten Herkunftsangaben.</param>
    /// <param name="libraryManager">Die Bibliotheksverwaltung.</param>
    /// <param name="providerManager">Die Metadaten-Verwaltung (speichert Bilder).</param>
    /// <param name="imageProcessor">Die Bildverarbeitung (Cache-Tags).</param>
    public PosterService(
        Matcher matcher,
        AppliedState state,
        ILibraryManager libraryManager,
        IProviderManager providerManager,
        IImageProcessor imageProcessor)
    {
        _matcher = matcher;
        _state = state;
        _libraryManager = libraryManager;
        _providerManager = providerManager;
        _imageProcessor = imageProcessor;
    }

    /// <summary>
    /// Holt die Zuordnung von Titeln zu Elementen.
    /// </summary>
    internal Matcher Matcher => _matcher;

    /// <summary>
    /// Holt die gemerkten Herkunftsangaben.
    /// </summary>
    internal AppliedState State => _state;

    /// <summary>
    /// Sucht die Sicherung des Posters vor dem ersten Setzen.
    /// </summary>
    /// <param name="id">Die Element-ID.</param>
    /// <returns>Der Pfad der Sicherung oder <c>null</c>.</returns>
    internal static string? BackupFile(Guid id) =>
        Directory.Exists(AppliedState.BackupDir)
            ? Directory.EnumerateFiles(AppliedState.BackupDir, id.ToString("N", CultureInfo.InvariantCulture) + ".*").FirstOrDefault()
            : null;

    /// <summary>
    /// Prüft, ob das Element schon (praktisch) dieses Bild hat; erkennt auch umkodierte Poster.
    /// </summary>
    /// <param name="target">Das Element.</param>
    /// <param name="imageKey">Der Cache-Schlüssel des Vergleichsbilds.</param>
    /// <param name="loadImage">Lädt das Vergleichsbild, falls seine Signatur noch fehlt.</param>
    /// <returns><c>true</c>, wenn es dasselbe Poster ist.</returns>
    internal static bool LooksSame(BaseItem target, string imageKey, Func<byte[]?> loadImage)
    {
        var info = target.GetImageInfo(ImageType.Primary, 0);
        if (info is null || !info.IsLocalFile || !File.Exists(info.Path))
        {
            return false;
        }

        var key = string.Create(CultureInfo.InvariantCulture, $"cur:{target.Id:N}:{info.DateModified.Ticks}:{info.Path}");
        var cur = ImageTools.Signature(key, () => File.ReadAllBytes(info.Path));
        var neu = ImageTools.Signature(imageKey, loadImage);
        return ImageTools.Same(cur, neu);
    }

    /// <summary>
    /// Prüft, ob ein gemerktes Set-Poster noch gilt, also nicht nachträglich in Jellyfin ersetzt wurde.
    /// </summary>
    /// <param name="item">Das Element.</param>
    /// <param name="rec">Die gemerkte Herkunft.</param>
    /// <returns><c>false</c>, wenn das Poster ersetzt wurde; sonst <c>true</c> (auch ohne Fingerabdruck).</returns>
    internal static bool StillApplied(BaseItem item, AppliedRecord rec) => rec.StillApplied(item.GetImageInfo(ImageType.Primary, 0)) != false;

    /// <summary>
    /// Holt das Cache-Tag des aktuellen Posters (für Bildadressen in der Oberfläche).
    /// </summary>
    /// <param name="item">Das Element.</param>
    /// <returns>Das Tag oder <c>null</c> ohne Poster.</returns>
    internal string? CurrentTag(BaseItem item)
    {
        var info = item.GetImageInfo(ImageType.Primary, 0);
        return info is null ? null : _imageProcessor.GetImageCacheTag(item, info);
    }

    /// <summary>
    /// Holt die gemerkte Herkunft eines Elements, sofern sein Poster seitdem nicht ersetzt wurde.
    /// </summary>
    /// <param name="item">Das Element.</param>
    /// <returns>Die Herkunft oder <c>null</c>.</returns>
    internal AppliedRecord? CurrentRecord(BaseItem item) =>
        _state.Get(item.Id) is AppliedRecord rec && StillApplied(item, rec) ? rec : null;

    /// <summary>
    /// Setzt ein Poster (Bilddaten, z. B. frisch von ThePosterDB) auf ein Element: vorher das bisherige einmalig sichern,
    /// danach Herkunft und Fingerabdruck des gespeicherten Bildes merken.
    /// </summary>
    /// <param name="target">Das Element.</param>
    /// <param name="raw">Die Bilddaten.</param>
    /// <param name="creator">Der Ersteller des Sets.</param>
    /// <param name="packName">Der Anzeigename des Sets.</param>
    /// <param name="packId">Die Pack-ID („tpdb:&lt;Set-ID&gt;“).</param>
    /// <param name="file">Der Titel des Posters im Set.</param>
    /// <param name="ct">Das Abbruch-Token – gilt nur fürs Warten; einmal begonnen, wird das Poster fertig gesetzt und gemerkt.</param>
    /// <returns>Eine Aufgabe, die das Setzen darstellt.</returns>
    internal async Task ApplyBytesAsync(BaseItem target, byte[] raw, string? creator, string packName, string packId, string file, CancellationToken ct)
    {
        var data = ImageTools.ForUpload(raw);
        await ApplyLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Ab hier nicht mehr abbrechbar: Speichern, Datenbank und Herkunft gehören zusammen (sonst wäre ein Poster gesetzt,
            // aber nicht gemerkt – und gälte beim nächsten Mal als „von Hand ersetzt“).
            Backup(target);
            using (var ms = new MemoryStream(data))
            {
                await _providerManager.SaveImage(target, ms, "image/jpeg", ImageType.Primary, null, CancellationToken.None).ConfigureAwait(false);
            }

            await target.UpdateToRepositoryAsync(ItemUpdateType.ImageUpdate, CancellationToken.None).ConfigureAwait(false);
            Remember(target, creator, packName, packId, file);
        }
        finally
        {
            ApplyLock.Release();
        }
    }

    /// <summary>
    /// Merkt die Herkunft des aktuellen Posters samt Fingerabdruck – auch für Poster, die Jellyfin selbst gesetzt hat
    /// (Auswahl im Dialog „Bilder bearbeiten“ über den Bildanbieter ThePosterDB).
    /// </summary>
    /// <param name="target">Das Element.</param>
    /// <param name="creator">Der Ersteller des Sets.</param>
    /// <param name="packName">Der Anzeigename des Sets.</param>
    /// <param name="packId">Die Pack-ID („tpdb:&lt;Set-ID&gt;“).</param>
    /// <param name="file">Der Titel des Posters im Set.</param>
    internal void Remember(BaseItem target, string? creator, string packName, string packId, string file)
    {
        var info = target.GetImageInfo(ImageType.Primary, 0);
        _state.Set(target.Id, new AppliedRecord
        {
            PackId = packId,
            PackName = packName,
            File = file,
            At = DateTime.UtcNow,
            Creator = creator,
            Source = "ThePosterDB",
            ImagePath = info?.Path,
            ImageDate = info?.DateModified,
        });
    }

    /// <summary>
    /// Setzt das Poster eines Elements auf die Sicherung vor dem ersten Setzen zurück.
    /// </summary>
    /// <param name="id">Die Element-ID.</param>
    /// <param name="ct">Das Abbruch-Token – gilt nur fürs Warten; einmal begonnen, wird fertig zurückgespielt.</param>
    /// <returns><c>null</c> bei Erfolg, sonst eine Fehlermeldung.</returns>
    [SuppressMessage("Security", "CA3003:Code auf Sicherheitsrisiken durch Dateipfadeinschleusung überprüfen", Justification = "Der Pfad stammt aus dem festen Sicherungsordner, gesucht über die Element-ID (Guid) – keine Pfadteile aus der Anfrage.")]
    internal async Task<string?> UndoAsync(Guid id, CancellationToken ct)
    {
        var item = _libraryManager.GetItemById(id);
        var b = BackupFile(id);
        if (item is null || b is null)
        {
            return Localizer.T("err.noBackup");
        }

        var ext = Path.GetExtension(b);
        if (ext.Equals(".none", StringComparison.OrdinalIgnoreCase))
        {
            return Localizer.T("err.noPosterBefore");
        }

        await ApplyLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Ab hier nicht mehr abbrechbar (wie beim Setzen).
            var none = CancellationToken.None;
            if (ext.Equals(".url", StringComparison.OrdinalIgnoreCase))
            {
                var url = (await File.ReadAllTextAsync(b, none).ConfigureAwait(false)).Trim();
                await _providerManager.SaveImage(item, url, ImageType.Primary, null, none).ConfigureAwait(false);
            }
            else
            {
                var mime = ext.Equals(".png", StringComparison.OrdinalIgnoreCase) ? "image/png"
                    : ext.Equals(".webp", StringComparison.OrdinalIgnoreCase) ? "image/webp"
                    : "image/jpeg";
                var fs = File.OpenRead(b);
                await using (fs.ConfigureAwait(false))
                {
                    await _providerManager.SaveImage(item, fs, mime, ImageType.Primary, null, none).ConfigureAwait(false);
                }
            }

            await item.UpdateToRepositoryAsync(ItemUpdateType.ImageUpdate, none).ConfigureAwait(false);
            _state.Set(id, null);
            return null;
        }
        finally
        {
            ApplyLock.Release();
        }
    }

    // Das aktuelle Poster einmalig sichern – nie ein schon ersetztes überschreiben.
    private static void Backup(BaseItem item)
    {
        if (BackupFile(item.Id) is not null)
        {
            return;
        }

        Directory.CreateDirectory(AppliedState.BackupDir);
        var baseName = Path.Combine(AppliedState.BackupDir, item.Id.ToString("N", CultureInfo.InvariantCulture));
        var info = item.GetImageInfo(ImageType.Primary, 0);
        if (info is null)
        {
            File.WriteAllText(baseName + ".none", string.Empty);
        }
        else if (info.IsLocalFile && File.Exists(info.Path))
        {
            var ext = Path.GetExtension(info.Path);
            File.Copy(info.Path, baseName + (string.IsNullOrEmpty(ext) ? ".jpg" : ext));
        }
        else
        {
            File.WriteAllText(baseName + ".url", info.Path);
        }
    }
}
