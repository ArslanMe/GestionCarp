using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;
using GestionCarp.Core.Rename;
using GestionCarp.Core.Watch;

namespace GestionCarp.App.Services;

/// <summary>
/// Vigila las carpetas configuradas con FileSystemWatcher. Cuando un archivo nuevo lleva un rato sin cambiar
/// (descarga o copia terminada), lo renombra y/o lo organiza según su regla. Todo queda en el historial
/// para poder deshacerlo con Ctrl+Z.
/// </summary>
public sealed class FolderWatchService : IDisposable
{
    private sealed class Watched
    {
        public required WatchRule Rule { get; init; }
        public required FileSystemWatcher Watcher { get; init; }
        public required ArrivalTracker Tracker { get; init; }
    }

    private static readonly string PresetsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GestionCarp", "presets.json");

    private readonly RenameService _service;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly List<Watched> _watched = new();
    private List<WatchRule> _rules = new();
    private bool _busy;
    private bool _paused;
    private int _ticks;

    private readonly Action _rulesChanged;

    /// <param name="rulesChanged">Para guardar los ajustes cuando cambia algo de una regla (fecha de la última limpieza).</param>
    public FolderWatchService(RenameService service, Action rulesChanged)
    {
        _service = service;
        _rulesChanged = rulesChanged;
        _timer.Tick += (_, _) => Tick();
    }

    /// <summary>Se procesaron archivos (en el hilo de la interfaz).</summary>
    public event Action<WatchOutcome, bool>? Processed;

    /// <summary>Resultado de una limpieza programada: archivos olvidados, si se mandaron a la Papelera y cuántos.</summary>
    public event Action<WatchRule, List<StaleFile>, IReadOnlyCollection<string>, bool>? CleanupChecked;

    /// <summary>Cambió lo que se vigila o cuántos archivos esperan.</summary>
    public event Action? StateChanged;

    public bool Paused
    {
        get => _paused;
        set { _paused = value; StateChanged?.Invoke(); }
    }

    /// <summary>Reglas activas que se están vigilando ahora mismo.</summary>
    public int ActiveCount => _watched.Count;

    public int PendingCount => _watched.Sum(w => w.Tracker.PendingCount);

    public bool IsBusy => _busy;

    /// <summary>mi-antivirus, si está instalado (para las reglas con «Escanear antes de procesar»).</summary>
    public GestionCarp.Core.Security.AntivirusClient? Antivirus { get; set; }

    /// <summary>¿La regla se está vigilando? (false si está desactivada o su carpeta no existe).</summary>
    public bool IsWatching(WatchRule rule) => _watched.Any(w => w.Rule.Id == rule.Id);

    /// <summary>Aplica una lista de reglas nueva (o modificada): vuelve a crear los vigilantes.</summary>
    public void Apply(IEnumerable<WatchRule> rules)
    {
        _rules = rules.ToList();
        // Al editar una regla se conservan los archivos que estaban esperando a terminar de llegar.
        var trackers = _watched.ToDictionary(w => w.Rule.Id, w => w.Tracker);
        foreach (var w in _watched) w.Watcher.Dispose();
        _watched.Clear();

        foreach (var rule in _rules.Where(r => r.Enabled && r.HasAction && Directory.Exists(r.Folder)))
        {
            try
            {
                var watcher = new FileSystemWatcher(rule.Folder)
                {
                    IncludeSubdirectories = rule.IncludeSubfolders,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite,
                    InternalBufferSize = 64 * 1024,
                };
                var watched = new Watched { Rule = rule, Watcher = watcher, Tracker = trackers.GetValueOrDefault(rule.Id) ?? new ArrivalTracker() };
                void OnPath(string path)
                {
                    if (rule.Accepts(path)) watched.Tracker.Touch(path, DateTime.Now);
                }
                watcher.Created += (_, e) => OnPath(e.FullPath);
                watcher.Changed += (_, e) => OnPath(e.FullPath);
                watcher.Renamed += (_, e) => OnPath(e.FullPath); // «peli.mkv.crdownload» → «peli.mkv»
                watcher.EnableRaisingEvents = true;
                _watched.Add(watched);
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
            {
            }
        }

        if (_watched.Count > 0 || _rules.Any(r => r.IsActive)) _timer.Start(); else _timer.Stop();
        _ticks = 0;
        StateChanged?.Invoke();
    }

    private void Tick()
    {
        // Cada ~30 s se reintentan las carpetas que no existían (una memoria USB que se conecta, una unidad de red…).
        if (++_ticks % 15 == 0 && _rules.Any(r => r.Enabled && r.HasAction && Directory.Exists(r.Folder) && !IsWatching(r)))
            Apply(_rules);

        if (_paused || _busy) return;
        var now = DateTime.Now;

        // Limpieza programada: se mira al arrancar y luego cada ~5 minutos si a alguna regla le toca (una vez al día).
        if (_ticks % 150 == 1)
        {
            var due = _rules.FirstOrDefault(r => WatchCleanup.IsDue(r, now));
            if (due is not null) { _ = CheckCleanupAsync(due, manual: false); return; }
        }
        var work = new List<(Watched Watched, List<string> Files)>();
        foreach (var w in _watched)
        {
            var ready = w.Tracker.TakeReady(now, TimeSpan.FromSeconds(Math.Max(2, w.Rule.DelaySeconds)), Probe, IsLocked);
            if (ready.Count > 0) work.Add((w, ready));
        }
        StateChanged?.Invoke();
        if (work.Count > 0) _ = RunAsync(work.Select(x => (x.Watched.Rule, x.Files, (ArrivalTracker?)x.Watched.Tracker)).ToList(), manual: false);
    }

    /// <summary>«Procesar ahora»: aplica la regla a lo que ya hay en la carpeta.</summary>
    public Task ProcessExistingAsync(WatchRule rule)
    {
        var tracker = _watched.FirstOrDefault(w => w.Rule.Id == rule.Id)?.Tracker;
        return RunAsync(new List<(WatchRule, List<string>, ArrivalTracker?)> { (rule, WatchProcessor.ExistingFiles(rule), tracker) }, manual: true);
    }

    private async Task RunAsync(List<(WatchRule Rule, List<string> Files, ArrivalTracker? Tracker)> work, bool manual)
    {
        if (_busy) return;
        _busy = true;
        StateChanged?.Invoke();
        try
        {
            foreach (var (rule, files, tracker) in work)
            {
                if (files.Count == 0) continue;
                // Mientras se procesa, se ignoran los avisos de esos archivos (los genera la propia vigilancia).
                foreach (var file in files) tracker?.Suppress(file, DateTime.Now.AddMinutes(2));
                var outcome = await WatchScan.ProcessAsync(rule, files, LoadPreset(rule.RenamePreset), Antivirus, tracker);
                foreach (var output in outcome.Outputs) tracker?.Suppress(output, DateTime.Now.AddMinutes(2));
                foreach (var result in outcome.Results) _service.Record(result);
                Processed?.Invoke(outcome, manual);
            }
        }
        finally
        {
            _busy = false;
            StateChanged?.Invoke();
        }
    }

    /// <summary>
    /// Revisa lo que lleva mucho sin usarse en la carpeta de la regla: avisa o lo manda a la Papelera
    /// (en memorias USB y unidades de red solo avisa, porque ahí no hay Papelera).
    /// </summary>
    public async Task CheckCleanupAsync(WatchRule rule, bool manual)
    {
        if (_busy) return;
        _busy = true;
        StateChanged?.Invoke();
        try
        {
            var now = DateTime.Now;
            var stale = await Task.Run(() => WatchCleanup.FindStale(rule, now));
            IReadOnlyCollection<string> recycled = Array.Empty<string>();
            bool toBin = rule.CleanupToRecycleBin && RecycleBin.HasRecycleBin(rule.Folder);
            if (toBin && stale.Count > 0)
            {
                var tracker = _watched.FirstOrDefault(w => w.Rule.Id == rule.Id)?.Tracker;
                foreach (var file in stale) tracker?.Suppress(file.Path, now.AddMinutes(2));
                recycled = await Task.Run(() => RecycleBin.Send(stale.Select(f => f.Path).ToList()));
            }
            rule.LastCleanup = now;
            _rulesChanged();
            if (stale.Count > 0 || manual) CleanupChecked?.Invoke(rule, stale, recycled, manual);
        }
        finally
        {
            _busy = false;
            StateChanged?.Invoke();
        }
    }

    /// <summary>Se lee cada vez, para usar siempre la última versión guardada en el renombrador.</summary>
    private static IReadOnlyList<RenameRule>? LoadPreset(string name)
    {
        if (name.Trim().Length == 0) return null;
        var preset = new PresetStore(PresetsPath).Find(name);
        return preset is null ? null : PresetStore.Clone(preset.Rules);
    }

    private static long? Probe(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? info.Length : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Otro programa lo tiene abierto para escribir (todavía se está descargando o copiando).</summary>
    private static bool IsLocked(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return false;
        }
        catch (IOException)
        {
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        _timer.Stop();
        foreach (var w in _watched) w.Watcher.Dispose();
        _watched.Clear();
    }
}
