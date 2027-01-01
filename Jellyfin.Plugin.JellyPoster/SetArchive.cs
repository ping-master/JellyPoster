using System.IO.Compression;

namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Ein geladenes Set-ZIP auf der Platte. Die Bilder heißen darin wie beim Einzel-Download, z. B. „Breaking Bad (2008) - Season 1.jpg“;
/// genommen wird nur, was eindeutig zu einer Karte passt.
/// </summary>
internal sealed class SetArchive
{
    private const long MaxEntryBytes = ImageTools.MaxFileBytes;

    private readonly string _file;
    private readonly IReadOnlyList<string> _names;

    private SetArchive(string file, IReadOnlyList<string> names)
    {
        _file = file;
        _names = names;
    }

    /// <summary>
    /// Holt die Zahl der Bilder im ZIP.
    /// </summary>
    public int Count => _names.Count;

    /// <summary>
    /// Öffnet ein ZIP und liest die Namen der Bilder.
    /// </summary>
    /// <param name="file">Die Datei.</param>
    /// <returns>Das ZIP.</returns>
    /// <exception cref="InvalidDataException">Kein ZIP oder keine Bilder darin.</exception>
    internal static SetArchive Open(string file)
    {
        using var z = ZipFile.OpenRead(file);
        var names = z.Entries.Where(e => e.Length > 0 && !e.FullName.EndsWith('/')).Select(e => e.FullName).ToList();
        return names.Count == 0 ? throw new InvalidDataException(Localizer.T("err.zipEmpty")) : new SetArchive(file, names);
    }

    /// <summary>
    /// Sucht das Bild einer Karte im ZIP: zuerst unter dem Download-Namen der Karte, sonst unter ihrem Titel mit beliebiger Endung,
    /// zuletzt ohne Satz- und Sonderzeichen. Gilt nur, wenn Karte und Bild auf der jeweiligen Stufe eindeutig sind.
    /// </summary>
    /// <param name="card">Die Karte.</param>
    /// <param name="groupCards">Alle Karten desselben ZIPs (für die Eindeutigkeit).</param>
    /// <param name="names">Die Namen im ZIP.</param>
    /// <returns>Der Name im ZIP oder <c>null</c>.</returns>
    internal static string? EntryFor(TpdbCard card, IReadOnlyCollection<TpdbCard> groupCards, IReadOnlyList<string> names)
    {
        if (!string.IsNullOrEmpty(card.FileName) && groupCards.Count(c => c.FileName == card.FileName) == 1
            && Single(names, n => BaseName(n) == card.FileName) is { } byFile)
        {
            return byFile;
        }

        if (card.Title.Length == 0)
        {
            return null;
        }

        if (groupCards.Count(c => c.Title == card.Title) == 1 && Single(names, n => Stem(n) == card.Title) is { } byTitle)
        {
            return byTitle;
        }

        var key = Key(card.Title);
        return key.Length > 0 && groupCards.Count(c => Key(c.Title) == key) == 1 ? Single(names, n => Key(Stem(n)) == key) : null;
    }

    /// <summary>
    /// Liest das Bild einer Karte aus dem ZIP.
    /// </summary>
    /// <param name="card">Die Karte.</param>
    /// <param name="groupCards">Alle Karten desselben ZIPs.</param>
    /// <returns>Die Bilddaten oder <c>null</c> (nicht eindeutig, fehlt, zu groß oder kein Bild).</returns>
    internal byte[]? TryRead(TpdbCard card, IReadOnlyCollection<TpdbCard> groupCards)
    {
        var name = EntryFor(card, groupCards, _names);
        if (name is null)
        {
            return null;
        }

        try
        {
            using var z = ZipFile.OpenRead(_file);
            var e = z.GetEntry(name);
            if (e is null || e.Length > MaxEntryBytes)
            {
                return null;
            }

            using var src = e.Open();
            using var ms = new MemoryStream((int)e.Length);
            var buf = new byte[81920];
            int n;
            while ((n = src.Read(buf, 0, buf.Length)) > 0)
            {
                if (ms.Length + n > MaxEntryBytes)
                {
                    return null;   // größer als angegeben
                }

                ms.Write(buf, 0, n);
            }

            var data = ms.ToArray();
            return ImageTools.LooksLikeImage(data) ? data : null;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return null;   // Datei inzwischen weg oder beschädigt: dann einzeln laden
        }
    }

    private static string? Single(IReadOnlyList<string> names, Func<string, bool> match)
    {
        string? hit = null;
        foreach (var n in names.Where(match))
        {
            if (hit is not null)
            {
                return null;
            }

            hit = n;
        }

        return hit;
    }

    // Letzter Teil des Pfads (ZIPs aus Windows trennen auch mit „\“).
    private static string BaseName(string name) => name[(name.LastIndexOfAny(['/', '\\']) + 1)..];

    private static string Stem(string name)
    {
        var b = BaseName(name);
        var dot = b.LastIndexOf('.');
        return dot > 0 ? b[..dot] : b;
    }

    // Nur Buchstaben und Ziffern, klein – falls ThePosterDB im ZIP Zeichen wie „:“ ersetzt.
    private static string Key(string s) => string.Concat(s.Where(char.IsLetterOrDigit)).ToUpperInvariant();
}
