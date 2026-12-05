namespace GestionCarp.Core.Watch;

/// <summary>
/// Lleva la cuenta de los archivos que van llegando a una carpeta vigilada y decide cuándo están «quietos»:
/// existen, su tamaño no cambia desde hace un rato y nadie los tiene abiertos para escribir.
/// </summary>
public sealed class ArrivalTracker
{
    private sealed class Entry
    {
        public DateTime LastEvent;
        public long Size = -1;
        public DateTime SizeSince;
    }

    private readonly Dictionary<string, Entry> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> _suppressed = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _attempts = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();

    public int PendingCount { get { lock (_lock) return _pending.Count; } }

    /// <summary>Algo pasó con este archivo (creado, cambiado o renombrado a este nombre).</summary>
    public void Touch(string path, DateTime now)
    {
        lock (_lock)
        {
            if (_suppressed.TryGetValue(path, out var until))
            {
                if (now < until) return;
                _suppressed.Remove(path);
            }
            if (!_pending.TryGetValue(path, out var entry)) _pending[path] = entry = new Entry { SizeSince = now };
            entry.LastEvent = now;
        }
    }

    /// <summary>Ignora durante un tiempo los avisos de un archivo (los que produce la propia vigilancia).</summary>
    public void Suppress(string path, DateTime until)
    {
        lock (_lock)
        {
            _suppressed[path] = until;
            _pending.Remove(path);
        }
    }

    /// <summary>
    /// Devuelve (y deja de vigilar) los archivos listos para procesar.
    /// </summary>
    /// <param name="probe">Tamaño del archivo, o null si ya no existe.</param>
    /// <param name="isBusy">true si otro programa lo tiene abierto (se sigue esperando).</param>
    public List<string> TakeReady(DateTime now, TimeSpan quiet, Func<string, long?> probe, Func<string, bool> isBusy)
    {
        var ready = new List<string>();
        lock (_lock)
        {
            foreach (var (path, entry) in _pending.ToList())
            {
                long? size = probe(path);
                if (size is null)
                {
                    _pending.Remove(path); // se borró o se renombró a otro nombre
                    continue;
                }
                if (size.Value != entry.Size)
                {
                    entry.Size = size.Value;
                    entry.SizeSince = now;
                    continue;
                }
                if (now - entry.LastEvent < quiet || now - entry.SizeSince < quiet) continue;
                if (isBusy(path)) { entry.SizeSince = now; continue; }
                ready.Add(path);
                _pending.Remove(path);
            }
            foreach (var (path, until) in _suppressed.ToList())
                if (now >= until) _suppressed.Remove(path);
        }
        return ready;
    }

    /// <summary>
    /// Vuelve a poner en espera un archivo que no se pudo revisar, para intentarlo a partir de <paramref name="at"/>.
    /// Devuelve el número de intento, o 0 si ya se intentó <paramref name="maxAttempts"/> veces (entonces se deja estar).
    /// </summary>
    public int Retry(string path, DateTime at, int maxAttempts)
    {
        lock (_lock)
        {
            int attempt = _attempts.GetValueOrDefault(path) + 1;
            if (attempt > maxAttempts)
            {
                _attempts.Remove(path);
                return 0;
            }
            _attempts[path] = attempt;
            _suppressed.Remove(path);
            _pending[path] = new Entry { LastEvent = at, SizeSince = at };
            return attempt;
        }
    }

    /// <summary>El archivo ya se revisó: se olvida la cuenta de intentos.</summary>
    public void ForgetAttempts(string path)
    {
        lock (_lock) _attempts.Remove(path);
    }

    public void Clear()
    {
        lock (_lock) _pending.Clear();
    }
}
