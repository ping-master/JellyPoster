using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Verwaltet die eine Server-Sitzung bei ThePosterDB, den Set-Cache und die öffentlichen Vorschaubilder.
/// </summary>
public sealed class TpdbClient : IDisposable
{
    /// <summary>
    /// Die Adresse, unter der ThePosterDB die öffentlichen Vorschaubilder ausliefert.
    /// </summary>
    internal const string CdnPrefix = "https://images.theposterdb.com/";

    /// <summary>
    /// Die Browser-Kennung, wenn in den Einstellungen keine eingetragen ist.
    /// </summary>
    internal const string DefaultUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/143.0.0.0 Safari/537.36";

    private static readonly Regex Digits = new(@"^\d{1,10}$", RegexOptions.Compiled);
    private readonly ILogger<TpdbClient> _logger;
    private readonly TpdbSession _session;
    private readonly HttpClient _cdn;
    private readonly SemaphoreSlim _cdnGate = new(4, 4);

    /// <summary>
    /// Initialisiert eine neue Instanz der <see cref="TpdbClient"/> Klasse.
    /// </summary>
    /// <param name="loggers">Die Logger-Fabrik.</param>
    public TpdbClient(ILoggerFactory loggers)
    {
        ArgumentNullException.ThrowIfNull(loggers);
        _logger = loggers.CreateLogger<TpdbClient>();
        _session = new TpdbSession(loggers.CreateLogger<TpdbSession>(), SessionFile);
        _cdn = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(60) };
    }

    /// <summary>
    /// Holt die Browser-Kennung, in den Einstellungen änderbar.
    /// </summary>
    internal static string UserAgent =>
        string.IsNullOrWhiteSpace(JellyPosterPlugin.Instance?.Configuration.UserAgent) ? DefaultUserAgent : JellyPosterPlugin.Instance!.Configuration.UserAgent.Trim();

    /// <summary>
    /// Holt die eine ThePosterDB-Sitzung des Servers (eine Anmeldung pro Server, keine getrennten Logins).
    /// Sie gilt für alle Admins und für die geplante Aufgabe; die Cookies werden gespeichert, damit sie Neustarts überdauert.
    /// </summary>
    internal TpdbSession Session => _session;

    private static string CacheDir => Path.Combine(AppliedState.DataDir, "tpdb-cache");

    // Aufbau der Sets (welche Poster drin sind) – ändert sich selten, daher 7 Tage auf Platte.
    private static string SetDir => Path.Combine(AppliedState.DataDir, "tpdb-sets");

    // Die Sitzungs-Cookies der einen Server-Anmeldung (Passwort wird nie gespeichert).
    private static string SessionFile => Path.Combine(AppliedState.DataDir, "tpdb-sitzung.json");

    /// <inheritdoc />
    public void Dispose()
    {
        _session.Dispose();
        _cdn.Dispose();
        _cdnGate.Dispose();
    }

    /// <summary>
    /// Prüft, ob ein Text eine ThePosterDB-ID (nur Ziffern) ist.
    /// </summary>
    /// <param name="s">Der Text.</param>
    /// <returns><c>true</c>, wenn es eine ID ist.</returns>
    internal static bool IsId([NotNullWhen(true)] string? s) => s is not null && Digits.IsMatch(s);

    /// <summary>
    /// Liest den Aufbau eines Sets aus dem Platten-Cache (höchstens 7 Tage alt).
    /// </summary>
    /// <param name="setId">Die Set-ID.</param>
    /// <returns>Das Set oder <c>null</c>.</returns>
    internal static TpdbSet? CachedSet(string setId)
    {
        if (!IsId(setId))
        {
            return null;
        }

        var path = Path.Combine(SetDir, setId + ".json");
        if (!File.Exists(path) || File.GetLastWriteTimeUtc(path) < DateTime.UtcNow.AddDays(-7))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<TpdbSet>(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return null;
        }
    }

    /// <summary>
    /// Speichert den Aufbau eines Sets – ohne die sitzungsabhängigen Download- und Herz-Links.
    /// </summary>
    /// <param name="set">Das Set.</param>
    internal static void StoreSet(TpdbSet set)
    {
        if (!IsId(set.Id) || set.Posters.Count == 0)
        {
            return;
        }

        var copy = new TpdbSet
        {
            Id = set.Id,
            Title = set.Title,
            Uploader = set.Uploader,
            Posters = set.Posters.Select(c => new TpdbCard
            {
                PosterId = c.PosterId,
                Type = c.Type,
                Title = c.Title,
                Uploader = c.Uploader,
                SetId = c.SetId,
                SetCount = c.SetCount,
                Preview = c.Preview,
                Page = c.Page,
            }).ToList(),
        };
        Directory.CreateDirectory(SetDir);
        var path = Path.Combine(SetDir, set.Id + ".json");
        var tmp = path + "." + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture) + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(copy));
        File.Move(tmp, path, true);
    }

    /// <summary>
    /// Meldet den Server bei ThePosterDB ab.
    /// </summary>
    internal void Logout() => _session.Forget();

    /// <summary>
    /// Holt den Aufbau eines Sets – aus dem Cache oder von ThePosterDB (dann gespeichert).
    /// </summary>
    /// <param name="setId">Die Set-ID.</param>
    /// <param name="ct">Das Abbruch-Token.</param>
    /// <returns>Das Set.</returns>
    internal async Task<TpdbSet> SetStructureAsync(string setId, CancellationToken ct)
    {
        var set = CachedSet(setId);
        if (set is not null)
        {
            return set;
        }

        set = await _session.SetAsync(setId, false, ct).ConfigureAwait(false);
        StoreSet(set);
        return set;
    }

    /// <summary>
    /// Holt ein öffentliches Vorschaubild (500×750) von images.theposterdb.com und speichert es dauerhaft zwischen.
    /// </summary>
    /// <param name="url">Die Adresse des Vorschaubilds (muss mit <see cref="CdnPrefix"/> beginnen).</param>
    /// <param name="ct">Das Abbruch-Token.</param>
    /// <returns>Die Bilddaten oder <c>null</c>.</returns>
    [SuppressMessage("Security", "CA5350:Schwachen Kryptografiealgorithmus nicht verwenden", Justification = "SHA1 dient nur als Dateiname im Vorschau-Cache, nicht der Sicherheit; ein Wechsel würde den vorhandenen Cache verwaisen lassen.")]
    [SuppressMessage("Security", "CA3003:Code auf Sicherheitsrisiken durch Dateipfadeinschleusung überprüfen", Justification = "Der Dateiname ist ein Hex-Hash der Adresse, der Ordner fest – Pfadteile aus der Anfrage gelangen nicht in den Pfad.")]
    internal async Task<byte[]?> PreviewAsync(string url, CancellationToken ct)
    {
        if (!url.StartsWith(CdnPrefix, StringComparison.Ordinal) || url.Contains("..", StringComparison.Ordinal))
        {
            return null;
        }

        var name = Convert.ToHexStringLower(SHA1.HashData(Encoding.UTF8.GetBytes(url)));
        var path = Path.Combine(CacheDir, name + ".jpg");
        if (File.Exists(path))
        {
            return await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
        }

        await _cdnGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.UserAgent.ParseAdd(UserAgent);
            req.Headers.Accept.ParseAdd("image/avif,image/webp,image/apng,image/svg+xml,image/*,*/*;q=0.8");
            req.Headers.AcceptLanguage.ParseAdd("en-US,en;q=0.9");
            req.Headers.Referrer = new Uri(TpdbSession.Base + "/");
            using var res = await _cdn.SendAsync(req, ct).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode)
            {
                return null;
            }

            var data = await res.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            if (!ImageTools.LooksLikeImage(data))
            {
                return null;
            }

            Directory.CreateDirectory(CacheDir);
            var tmp = path + "." + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture) + ".tmp";
            await File.WriteAllBytesAsync(tmp, data, ct).ConfigureAwait(false);
            File.Move(tmp, path, true);
            return data;
        }
        catch (HttpRequestException ex)
        {
            _logger.PreviewFailed(ex, url);
            return null;
        }
        finally
        {
            _cdnGate.Release();
        }
    }
}
