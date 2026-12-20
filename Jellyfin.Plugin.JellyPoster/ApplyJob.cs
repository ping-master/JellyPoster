namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Ein Hintergrundauftrag: mehrere Titel nacheinander mit Postern aus Sets versorgen (Reihe, Set für die ganze Bibliothek).
/// Läuft am Server, unabhängig davon, ob die Seite offen bleibt. Fortschritt wird von einem Thread geschrieben und von
/// Anfragen gelesen, daher alles unter einer Sperre.
/// </summary>
public sealed class ApplyJob
{
    private readonly Lock _gate = new();
    private readonly List<ApplyError> _errors = [];
    private string _state = "queued";
    private int _done;
    private int _ok;
    private string? _current;
    private bool _remembered;
    private DateTime? _finished;

    /// <summary>
    /// Initialisiert eine neue Instanz der <see cref="ApplyJob"/> Klasse.
    /// </summary>
    /// <param name="id">Die Auftrags-ID.</param>
    /// <param name="kind">Die Art: „reihe“ oder „set“.</param>
    /// <param name="title">Der Titel für die Anzeige.</param>
    /// <param name="context">Die Ansicht, aus der er gestartet wurde.</param>
    /// <param name="setId">Das Set, das danach gemerkt wird; <c>null</c> = keins.</param>
    /// <param name="steps">Die Titel.</param>
    internal ApplyJob(string id, string kind, string title, string? context, string? setId, IReadOnlyList<ApplyJobStep> steps)
    {
        Id = id;
        Kind = kind;
        Title = title;
        Context = context;
        SetId = setId;
        Steps = steps;
        Created = DateTime.UtcNow;
    }

    /// <summary>
    /// Holt die Auftrags-ID.
    /// </summary>
    public string Id { get; }

    /// <summary>
    /// Holt die Art: „reihe“ oder „set“.
    /// </summary>
    public string Kind { get; }

    /// <summary>
    /// Holt den Titel für die Anzeige.
    /// </summary>
    public string Title { get; }

    /// <summary>
    /// Holt die Ansicht, aus der er gestartet wurde.
    /// </summary>
    public string? Context { get; }

    /// <summary>
    /// Holt das Set, das danach gemerkt wird (<c>null</c> = keins).
    /// </summary>
    public string? SetId { get; }

    /// <summary>
    /// Holt die Titel.
    /// </summary>
    public IReadOnlyList<ApplyJobStep> Steps { get; }

    /// <summary>
    /// Holt den Zeitpunkt des Anlegens (UTC).
    /// </summary>
    public DateTime Created { get; }

    /// <summary>
    /// Holt die Zahl der bisher gesetzten Poster.
    /// </summary>
    public int Ok
    {
        get
        {
            lock (_gate)
            {
                return _ok;
            }
        }
    }

    /// <summary>
    /// Holt die Zahl der Fehler.
    /// </summary>
    public int ErrorCount
    {
        get
        {
            lock (_gate)
            {
                return _errors.Count;
            }
        }
    }

    /// <summary>
    /// Holt den Zeitpunkt des Endes (UTC); <c>null</c> = läuft noch.
    /// </summary>
    public DateTime? Finished
    {
        get
        {
            lock (_gate)
            {
                return _finished;
            }
        }
    }

    /// <summary>
    /// Holt eine Momentaufnahme für die Oberfläche.
    /// </summary>
    /// <returns>Der Stand.</returns>
    public ApplyJobStatus Snapshot()
    {
        lock (_gate)
        {
            return new ApplyJobStatus(Id, Kind, Title, Context, SetId, _state, _done, Steps.Count, _current, _ok, _errors.ToArray(), _remembered, Created, _finished);
        }
    }

    /// <summary>
    /// Meldet, dass ein Titel an der Reihe ist.
    /// </summary>
    /// <param name="label">Der Titel.</param>
    internal void Begin(string label)
    {
        lock (_gate)
        {
            _state = "running";
            _current = label;
        }
    }

    /// <summary>
    /// Meldet einen fertigen Titel.
    /// </summary>
    /// <param name="ok">Die Zahl der gesetzten Poster.</param>
    /// <param name="errors">Die Fehler.</param>
    internal void StepDone(int ok, IEnumerable<ApplyError> errors)
    {
        lock (_gate)
        {
            _ok += ok;
            _errors.AddRange(errors);
            _done++;
        }
    }

    /// <summary>
    /// Meldet einen Fehler außerhalb der Titel (z. B. abgelaufene Sitzung).
    /// </summary>
    /// <param name="error">Der Fehler.</param>
    internal void AddError(ApplyError error)
    {
        lock (_gate)
        {
            _errors.Add(error);
        }
    }

    /// <summary>
    /// Meldet, dass das Set durch diesen Auftrag gemerkt wurde.
    /// </summary>
    internal void MarkRemembered()
    {
        lock (_gate)
        {
            _remembered = true;
        }
    }

    /// <summary>
    /// Beendet den Auftrag (nur beim ersten Aufruf wirksam).
    /// </summary>
    /// <param name="cancelled">Ein Wert, der angibt, ob er wegen Server-Ende abgebrochen wurde.</param>
    internal void Finish(bool cancelled)
    {
        lock (_gate)
        {
            if (_finished is not null)
            {
                return;
            }

            _state = cancelled ? "cancelled" : "done";
            _current = null;
            _finished = DateTime.UtcNow;
        }
    }
}
