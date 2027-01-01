using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using SkiaSharp;

namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Bildwerkzeuge: Formate erkennen, nach JPEG umwandeln und grobe Signaturen für „sieht schon gleich aus“.
/// </summary>
internal static class ImageTools
{
    /// <summary>
    /// Die größte Bilddatei, die das Plugin annimmt (Einzel-Download und Eintrag im Set-ZIP).
    /// </summary>
    public const long MaxFileBytes = 50L * 1024 * 1024;

    // Größte Maße eines Bildes, das dekodiert wird: ein präpariertes PNG ist komprimiert klein, belegt ausgepackt aber Gigabytes.
    private const int MaxSide = 16000;
    private const long MaxPixels = 60_000_000;

    private static readonly object SaveLock = new();
    private static readonly Lazy<ConcurrentDictionary<string, byte[]?>> Signatures = new(LoadSignatures);
    private static volatile bool _dirty;

    private static string SignatureFile => Path.Combine(AppliedState.DataDir, "signaturen.json");

    /// <summary>
    /// Prüft, ob die Daten ein JPEG sind.
    /// </summary>
    /// <param name="data">Die Bilddaten.</param>
    /// <returns><c>true</c> bei JPEG.</returns>
    public static bool IsJpeg(byte[] data) => data.Length > 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF;

    /// <summary>
    /// Prüft, ob die Daten ein JPEG, PNG oder WebP sind (und nicht etwa eine HTML-Fehlerseite).
    /// </summary>
    /// <param name="d">Die Daten.</param>
    /// <returns><c>true</c>, wenn es nach einem Bild aussieht.</returns>
    public static bool LooksLikeImage(byte[] d) =>
        d.Length > 12 && ((d[0] == 0xFF && d[1] == 0xD8) || (d[0] == 0x89 && d[1] == 'P') || (d[0] == 'R' && d[1] == 'I' && d[8] == 'W' && d[9] == 'E'));

    /// <summary>
    /// Bestimmt den MIME-Typ anhand der ersten Bytes.
    /// </summary>
    /// <param name="d">Die Bilddaten.</param>
    /// <returns>„image/jpeg“, „image/png“ oder „image/webp“.</returns>
    public static string MimeType(byte[] d) =>
        d.Length > 1 && d[0] == 0x89 && d[1] == 'P' ? "image/png"
        : d.Length > 9 && d[0] == 'R' && d[8] == 'W' ? "image/webp"
        : "image/jpeg";

    /// <summary>
    /// Kodiert als JPEG, optional auf <paramref name="maxWidth"/> verkleinert. Transparenz kommt auf Schwarz
    /// (wie poster_import.py; transparente PNGs sähen in Jellyfin sonst fleckig aus).
    /// </summary>
    /// <param name="raw">Die Bilddaten.</param>
    /// <param name="maxWidth">Die größte Breite; <c>null</c> = Originalgröße.</param>
    /// <param name="quality">Die JPEG-Qualität (0–100).</param>
    /// <returns>Das JPEG.</returns>
    /// <exception cref="InvalidDataException">Das Bild ist nicht lesbar.</exception>
    [SuppressMessage("Maintainability", "CA1508:Toten bedingten Code vermeiden", Justification = "SkiaSharp liefert bei fehlendem Speicher null, obwohl die Signatur nicht-null verspricht.")]
    public static byte[] ToJpeg(byte[] raw, int? maxWidth, int quality)
    {
        using var data = SKData.CreateCopy(raw);
        CheckDimensions(data);
        using var img = SKImage.FromEncodedData(data) ?? throw new InvalidDataException(Localizer.T("err.imageUnreadable"));
        int w = img.Width, h = img.Height;
        if (maxWidth is int mw && w > mw)
        {
            h = Math.Max(1, (int)Math.Round(h * (double)mw / w));
            w = mw;
        }

        using var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul))
                            ?? throw new InvalidOperationException(Localizer.T("err.canvasUnavailable"));
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.Black);
        using var paint = new SKPaint();
        canvas.DrawImage(img, new SKRect(0, 0, w, h), new SKSamplingOptions(SKCubicResampler.Mitchell), paint);
        using var snap = surface.Snapshot();
        using var enc = snap.Encode(SKEncodedImageFormat.Jpeg, quality);
        return enc.ToArray();
    }

    /// <summary>
    /// Bereitet Bilddaten für Jellyfin auf: JPEGs unverändert (kein Qualitätsverlust), alles andere als JPEG 92. Übergroße Bilder
    /// werden abgelehnt – auch JPEGs, die Jellyfin sonst selbst dekodieren würde.
    /// </summary>
    /// <param name="raw">Die Bilddaten.</param>
    /// <returns>Das JPEG.</returns>
    /// <exception cref="InvalidDataException">Das Bild ist nicht lesbar oder zu groß.</exception>
    public static byte[] ForUpload(byte[] raw)
    {
        if (!IsJpeg(raw))
        {
            return ToJpeg(raw, null, 92);
        }

        using var data = SKData.CreateCopy(raw);
        CheckDimensions(data);
        return raw;
    }

    /// <summary>
    /// Legt die Signaturen dauerhaft ab, damit große PNG-Packs nur einmal dekodiert werden.
    /// </summary>
    public static void SaveSignatures()
    {
        if (!_dirty)
        {
            return;
        }

        lock (SaveLock)
        {
            _dirty = false;
            var data = Signatures.Value.Where(kv => kv.Value is not null).ToDictionary(kv => kv.Key, kv => Convert.ToBase64String(kv.Value!));
            Directory.CreateDirectory(AppliedState.DataDir);
            var tmp = SignatureFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(data));
            File.Move(tmp, SignatureFile, true);
        }
    }

    /// <summary>
    /// Entfernt Signaturen früherer Stände eines Posters („cur:&lt;Element&gt;:&lt;Zeitstempel&gt;:…“): Gilt für ein Element ein neuerer
    /// Stand, wird der alte nie wieder gefragt. Gespeichert wird beim nächsten <see cref="SaveSignatures"/>.
    /// </summary>
    /// <returns>Die Zahl der entfernten Einträge.</returns>
    public static int PruneSignatures()
    {
        var newest = new Dictionary<string, (long Ticks, string Key)>(StringComparer.Ordinal);
        var stale = new List<string>();
        foreach (var key in Signatures.Value.Keys)
        {
            var parts = key.Split(':', 4);
            if (parts.Length < 4 || parts[0] != "cur" || !long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks))
            {
                continue;
            }

            if (!newest.TryGetValue(parts[1], out var best))
            {
                newest[parts[1]] = (ticks, key);
            }
            else if (ticks > best.Ticks)
            {
                stale.Add(best.Key);
                newest[parts[1]] = (ticks, key);
            }
            else
            {
                stale.Add(key);
            }
        }

        foreach (var key in stale)
        {
            Signatures.Value.TryRemove(key, out _);
        }

        if (stale.Count > 0)
        {
            _dirty = true;
        }

        return stale.Count;
    }

    /// <summary>
    /// Holt eine grobe Bildsignatur (16×24 Graustufen) für „sieht schon gleich aus“ – sie übersteht Umkodieren PNG→JPEG.
    /// </summary>
    /// <param name="cacheKey">Der Schlüssel im Signatur-Cache.</param>
    /// <param name="load">Lädt die Bilddaten, falls die Signatur noch fehlt.</param>
    /// <returns>Die Signatur oder <c>null</c>, wenn das Bild nicht lesbar ist.</returns>
    public static byte[]? Signature(string cacheKey, Func<byte[]?> load)
    {
        return Signatures.Value.GetOrAdd(cacheKey, _ =>
        {
            try
            {
                var raw = load();
                _dirty = true;
                return raw is null ? null : Signature(raw);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
            {
                return null;
            }
        });
    }

    /// <summary>
    /// Vergleicht zwei Signaturen: mittlere Abweichung unter 0,035 gilt als dasselbe Poster.
    /// </summary>
    /// <param name="a">Die erste Signatur.</param>
    /// <param name="b">Die zweite Signatur.</param>
    /// <returns><c>true</c>, wenn es dasselbe Poster ist.</returns>
    public static bool Same(byte[]? a, byte[]? b)
    {
        if (a is null || b is null || a.Length != b.Length)
        {
            return false;
        }

        long sum = 0;
        for (var i = 0; i < a.Length; i++)
        {
            sum += Math.Abs(a[i] - b[i]);
        }

        return sum / (255.0 * a.Length) < 0.035;
    }

    // Maße aus dem Kopf der Datei (dekodiert nichts). Kennt SkiaSharp das Format nicht, bleibt es beim bisherigen Weg.
    [SuppressMessage("Maintainability", "CA1508:Toten bedingten Code vermeiden", Justification = "SKCodec.Create liefert bei unbekanntem Format null, obwohl die Signatur nicht-null verspricht.")]
    private static void CheckDimensions(SKData data)
    {
        using var codec = SKCodec.Create(data);
        if (codec is not null && TooLarge(codec.Info))
        {
            throw new InvalidDataException(Localizer.T("err.imageTooLarge"));
        }
    }

    private static bool TooLarge(SKImageInfo info) =>
        info.Width > MaxSide || info.Height > MaxSide || (long)info.Width * info.Height > MaxPixels;

    private static ConcurrentDictionary<string, byte[]?> LoadSignatures()
    {
        var d = new ConcurrentDictionary<string, byte[]?>(StringComparer.Ordinal);
        try
        {
            if (File.Exists(SignatureFile))
            {
                foreach (var kv in JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(SignatureFile)) ?? [])
                {
                    d[kv.Key] = Convert.FromBase64String(kv.Value);
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or FormatException or UnauthorizedAccessException)
        {
            d.Clear();   // kaputter Cache: neu aufbauen
        }

        return d;
    }

    [SuppressMessage("Maintainability", "CA1508:Toten bedingten Code vermeiden", Justification = "SKCodec.Create liefert bei unbekanntem Format null, obwohl die Signatur nicht-null verspricht.")]
    private static byte[]? Signature(byte[] raw)
    {
        using var data = SKData.CreateCopy(raw);
        using var codec = SKCodec.Create(data);
        if (codec is null || TooLarge(codec.Info))
        {
            return null;
        }

        var dims = codec.GetScaledDimensions(0.125f);   // bei JPEG schnelles Herunterskalieren schon beim Dekodieren
        var info = new SKImageInfo(dims.Width, dims.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var bmp = new SKBitmap(info);
        var res = codec.GetPixels(info, bmp.GetPixels());
        if (res != SKCodecResult.Success && res != SKCodecResult.IncompleteInput)
        {
            return null;
        }

        // Mittelwert je Feld (16×24) – robust gegen Umkodieren und unterschiedliche Größen.
        int w = bmp.Width, h = bmp.Height;
        var sum = new long[16 * 24];
        var cnt = new int[16 * 24];
        for (var y = 0; y < h; y++)
        {
            var cy = Math.Min(23, y * 24 / h);
            for (var x = 0; x < w; x++)
            {
                var c = bmp.GetPixel(x, y);
                var cell = (cy * 16) + Math.Min(15, x * 16 / w);
                sum[cell] += ((c.Red * 299) + (c.Green * 587) + (c.Blue * 114)) / 1000;
                cnt[cell]++;
            }
        }

        var sig = new byte[16 * 24];
        for (var i = 0; i < sig.Length; i++)
        {
            sig[i] = cnt[i] == 0 ? (byte)0 : (byte)(sum[i] / cnt[i]);
        }

        return sig;
    }
}
