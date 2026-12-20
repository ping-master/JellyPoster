using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Übersetzungen aus <c>Localization/&lt;Sprache&gt;.json</c> (eingebettet): ein flaches JSON je Sprache, Platzhalter <c>{{name}}</c>,
/// Mehrzahl über Schlüssel mit <c>_one</c>, <c>_few</c>, <c>_many</c>, <c>_other</c> … (Format „i18next JSON v4“, wie es Weblate und
/// Crowdin kennen). Englisch ist die Grundlage: fehlt ein Text (oder ist er leer), gilt der englische.
/// Die Sprache gilt je Anfrage (<see cref="Current"/>, gesetzt aus dem Parameter <c>lang</c> der Plugin-Seite); ohne Anfrage –
/// geplante Aufgabe, Automatik – die Anzeigesprache des Servers.
/// </summary>
internal static class Localizer
{
    /// <summary>
    /// Die Grundsprache; ihre Datei muss jeden Schlüssel enthalten.
    /// </summary>
    internal const string Fallback = "en";

    private const string Prefix = "Jellyfin.Plugin.JellyPoster.Localization.";
    private static readonly AsyncLocal<string?> CurrentLanguage = new();
    private static readonly Lazy<Dictionary<string, Dictionary<string, string>>> Files = new(Load);
    private static readonly ConcurrentDictionary<string, IReadOnlyDictionary<string, string>> MergedCache = new(StringComparer.Ordinal);

    /// <summary>
    /// Holt oder setzt die Abfrage der Anzeigesprache des Servers (Jellyfin: Einstellungen → Allgemein → Bevorzugte Sprache).
    /// </summary>
    internal static Func<string?>? ServerLanguage { get; set; }

    /// <summary>
    /// Holt oder setzt die Sprache der laufenden Anfrage bzw. des laufenden Auftrags; <c>null</c> = Serversprache.
    /// </summary>
    internal static string? Current
    {
        get => CurrentLanguage.Value;
        set => CurrentLanguage.Value = value;
    }

    /// <summary>
    /// Holt die vorhandenen Sprachen (Kürzel klein, z. B. „de“, „pt-br“).
    /// </summary>
    internal static IReadOnlyCollection<string> Languages => Files.Value.Keys;

    /// <summary>
    /// Holt die Sprache, die gerade gilt (Anfrage, sonst Server, sonst Englisch), aufgelöst auf eine vorhandene Datei.
    /// </summary>
    internal static string Active => Resolve(Current ?? ServerLanguage?.Invoke());

    /// <summary>
    /// Findet zu einem Sprachkürzel die passende vorhandene Sprache: genau („pt-br“), sonst die Grundsprache („pt“), sonst Englisch.
    /// </summary>
    /// <param name="language">Das Kürzel, z. B. „de-DE“ oder „en_US“.</param>
    /// <returns>Das Kürzel einer vorhandenen Sprache.</returns>
    internal static string Resolve(string? language)
    {
        var code = Normalize(language);
        if (code.Length == 0)
        {
            return Fallback;
        }

        if (Files.Value.ContainsKey(code))
        {
            return code;
        }

        var dash = code.IndexOf('-', StringComparison.Ordinal);
        return dash > 0 && Files.Value.ContainsKey(code[..dash]) ? code[..dash] : Fallback;
    }

    /// <summary>
    /// Alle Texte einer Sprache, ergänzt um die der Grundsprache und die englischen (für die Plugin-Seite).
    /// </summary>
    /// <param name="language">Eine vorhandene Sprache (siehe <see cref="Resolve"/>).</param>
    /// <returns>Schlüssel → Text.</returns>
    internal static IReadOnlyDictionary<string, string> Merged(string language) => MergedCache.GetOrAdd(language, l =>
    {
        var all = new Dictionary<string, string>(Files.Value[Fallback], StringComparer.Ordinal);
        var dash = l.IndexOf('-', StringComparison.Ordinal);
        foreach (var part in dash > 0 ? new[] { l[..dash], l } : [l])
        {
            if (part != Fallback && Files.Value.TryGetValue(part, out var file))
            {
                foreach (var (k, v) in file)
                {
                    if (v.Length > 0)
                    {
                        all[k] = v;
                    }
                }
            }
        }

        return all;
    });

    /// <summary>
    /// Ein Text in der geltenden Sprache.
    /// </summary>
    /// <param name="key">Der Schlüssel.</param>
    /// <returns>Der Text; fehlt er überall, der Schlüssel selbst.</returns>
    internal static string T(string key) => Format(Active, key, []);

    /// <summary>
    /// Ein Text in der geltenden Sprache mit Platzhaltern; heißt ein Wert <c>count</c>, wählt er die Mehrzahlform.
    /// </summary>
    /// <param name="key">Der Schlüssel.</param>
    /// <param name="args">Die Werte für <c>{{name}}</c>.</param>
    /// <returns>Der Text; fehlt er überall, der Schlüssel selbst.</returns>
    internal static string T(string key, params (string Name, object? Value)[] args) => Format(Active, key, args);

    /// <summary>
    /// Die Mehrzahlform (CLDR-Kategorie) einer ganzen Zahl für eine Sprache. Deckt die verbreiteten Sprachfamilien ab; die
    /// Plugin-Seite nimmt dafür <c>Intl.PluralRules</c> des Browsers.
    /// </summary>
    /// <param name="language">Die Sprache.</param>
    /// <param name="n">Die Zahl.</param>
    /// <returns>„zero“, „one“, „two“, „few“, „many“ oder „other“.</returns>
    internal static string Plural(string language, long n)
    {
        var code = Normalize(language);
        var dash = code.IndexOf('-', StringComparison.Ordinal);
        var lang = dash > 0 ? code[..dash] : code;
        n = Math.Abs(n);
        long m10 = n % 10, m100 = n % 100;
        bool Few() => m10 is >= 2 and <= 4 && m100 is not (>= 12 and <= 14);
        return lang switch
        {
            "ja" or "zh" or "ko" or "vi" or "th" or "id" or "ms" or "lo" or "my" or "km" => "other",
            "fr" => n is 0 or 1 ? "one" : n % 1000000 == 0 ? "many" : "other",
            "pt" => code == "pt-pt" ? (n == 1 ? "one" : "other") : n is 0 or 1 ? "one" : "other",
            "ru" or "uk" or "be" => m10 == 1 && m100 != 11 ? "one" : Few() ? "few" : "many",
            "hr" or "sr" or "bs" => m10 == 1 && m100 != 11 ? "one" : Few() ? "few" : "other",
            "pl" => n == 1 ? "one" : Few() ? "few" : "many",
            "cs" or "sk" => n == 1 ? "one" : n is >= 2 and <= 4 ? "few" : "other",
            "ar" => n == 0 ? "zero" : n == 1 ? "one" : n == 2 ? "two" : m100 is >= 3 and <= 10 ? "few" : m100 >= 11 ? "many" : "other",
            "he" => n == 1 ? "one" : n == 2 ? "two" : "other",
            _ => n == 1 ? "one" : "other",
        };
    }

    private static string Format(string language, string key, (string Name, object? Value)[] args)
    {
        var texts = Merged(language);
        string? text = null;
        foreach (var (name, value) in args)
        {
            if (name == "count" && value is IConvertible c)
            {
                var n = c.ToInt64(CultureInfo.InvariantCulture);
                if (!texts.TryGetValue(key + "_" + Plural(language, n), out text))
                {
                    texts.TryGetValue(key + "_other", out text);
                }
            }
        }

        if (text is null && !texts.TryGetValue(key, out text))
        {
            return key;
        }

        if (args.Length == 0)
        {
            return text;
        }

        var culture = CultureFor(language);
        var sb = new StringBuilder(text);
        foreach (var (name, value) in args)
        {
            sb.Replace("{{" + name + "}}", Convert.ToString(value, culture));
        }

        return sb.ToString();
    }

    private static CultureInfo CultureFor(string language)
    {
        try
        {
            return CultureInfo.GetCultureInfo(language);
        }
        catch (CultureNotFoundException)
        {
            return CultureInfo.InvariantCulture;
        }
    }

    [SuppressMessage("Globalization", "CA1308:Normalize strings to uppercase", Justification = "Sprachkürzel klein wie bei Jellyfin (de, pt-br) und den Dateinamen.")]
    private static string Normalize(string? language) =>
        (language ?? string.Empty).Trim().Replace('_', '-').ToLowerInvariant();

    private static Dictionary<string, Dictionary<string, string>> Load()
    {
        var asm = typeof(Localizer).Assembly;
        var files = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var name in asm.GetManifestResourceNames().Where(n => n.StartsWith(Prefix, StringComparison.Ordinal) && n.EndsWith(".json", StringComparison.Ordinal)))
        {
            using var s = asm.GetManifestResourceStream(name);
            if (s is null)
            {
                continue;
            }

            var lang = Normalize(name[Prefix.Length..^".json".Length]);
            files[lang] = JsonSerializer.Deserialize<Dictionary<string, string>>(s) ?? [];
        }

        if (!files.ContainsKey(Fallback))
        {
            throw new InvalidOperationException("Localization/" + Fallback + ".json is missing.");
        }

        return files;
    }
}
