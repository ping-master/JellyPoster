using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Lesen und Schreiben der Zustandsdateien (applied.json, gemerkte Sets, Zuordnungen …): Schreiben über eine eindeutige
/// Temp-Datei, die vor dem Umbenennen auf die Platte geschrieben wird, die vorige Fassung bleibt als „.bak“. Eine kaputte Datei
/// wird beim Lesen beiseitegelegt (nicht überschrieben) und die Sicherung versucht – erst danach beginnt der Speicher leer.
/// </summary>
internal static class StateFile
{
    /// <summary>
    /// Liest eine Zustandsdatei.
    /// </summary>
    /// <typeparam name="T">Der Typ des Inhalts.</typeparam>
    /// <param name="path">Die Datei.</param>
    /// <param name="logger">Der Logger (für kaputte Dateien).</param>
    /// <returns>Der Inhalt; <c>null</c>, wenn es weder die Datei noch eine lesbare Sicherung gibt.</returns>
    internal static T? Load<T>(string path, ILogger logger)
        where T : class
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path));
        }
        catch (JsonException ex)
        {
            // Nicht still durch einen leeren Stand ersetzen: beiseitelegen, damit nichts verloren geht, dann die Sicherung versuchen.
            var aside = path + ".broken-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
            try
            {
                File.Move(path, aside, true);
            }
            catch (Exception moveEx) when (moveEx is IOException or UnauthorizedAccessException)
            {
                aside = path;
            }

            logger.StateFileBroken(ex, Path.GetFileName(path), Path.GetFileName(aside));
            var bak = path + ".bak";
            if (!File.Exists(bak))
            {
                return null;
            }

            try
            {
                var restored = JsonSerializer.Deserialize<T>(File.ReadAllText(bak));
                if (restored is not null)
                {
                    logger.StateFileRestored(Path.GetFileName(path));
                }

                return restored;
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }

    /// <summary>
    /// Schreibt eine Zustandsdatei: erst vollständig auf die Platte, dann in einem Schritt an ihre Stelle; die vorige Fassung bleibt als „.bak“.
    /// </summary>
    /// <typeparam name="T">Der Typ des Inhalts.</typeparam>
    /// <param name="path">Die Datei.</param>
    /// <param name="value">Der Inhalt.</param>
    internal static void Save<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = TempName(path);
        try
        {
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(fs, value);
                fs.Flush(true);
            }

            if (File.Exists(path))
            {
                File.Replace(tmp, path, path + ".bak", true);
            }
            else
            {
                File.Move(tmp, path);
            }
        }
        finally
        {
            DeleteQuietly(tmp);
        }
    }

    /// <summary>
    /// Schreibt eine Datei, die nur der Jellyfin-Benutzer lesen darf (außer unter Windows gleich mit Modus 600 angelegt, nicht erst
    /// nachträglich), in einem Schritt an ihre Stelle – ohne Sicherungskopie.
    /// </summary>
    /// <param name="path">Die Datei.</param>
    /// <param name="data">Der Inhalt.</param>
    /// <param name="stillWanted">Wird unmittelbar vor dem Ersetzen gefragt; <c>false</c> = doch nicht schreiben (z. B. inzwischen abgemeldet).</param>
    internal static void WritePrivate(string path, byte[] data, Func<bool>? stillWanted = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = TempName(path);
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            using (var fs = new FileStream(tmp, options))
            {
                fs.Write(data);
                fs.Flush(true);
            }

            if (stillWanted?.Invoke() != false)
            {
                File.Move(tmp, path, true);
            }
        }
        finally
        {
            DeleteQuietly(tmp);
        }
    }

    // Eindeutig, damit gleichzeitige Schreibvorgänge sich nicht gegenseitig die Temp-Datei wegnehmen.
    private static string TempName(string path) => path + "." + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture) + ".tmp";

    private static void DeleteQuietly(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Reste räumt die Aufgabe „Cache aufräumen“ weg.
        }
    }
}
