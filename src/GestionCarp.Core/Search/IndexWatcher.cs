using System.Collections.Concurrent;

namespace GestionCarp.Core.Search;

/// <summary>
/// Mantiene el índice al día: escucha los avisos de cambios del sistema de archivos en cada carpeta raíz
/// y los aplica en bloque cada medio segundo. Si Windows pierde avisos (muchos cambios a la vez), lo indica
/// para que se vuelva a indexar.
/// </summary>
public sealed class IndexWatcher : IDisposable
{
    private readonly FileIndex _index;
    private readonly List<FileSystemWatcher> _watchers = new();
    private readonly ConcurrentQueue<(WatcherChangeTypes Type, string Path, string? OldPath)> _pending = new();
    private readonly Timer _timer;
    private readonly HashSet<string> _excludedNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _excludedPaths = new();
    private readonly bool _skipHidden;
    private readonly IReadOnlyList<string> _roots;

    /// <param name="excludes">Las mismas exclusiones que al crear el índice: los cambios dentro de ellas se ignoran
    /// (cachés, AppData, navegadores… cambian sin parar y no están en el índice).</param>
    /// <param name="skipHidden">Ignorar lo que esté dentro de carpetas ocultas («.algo»), si el índice no las incluye.</param>
    public IndexWatcher(FileIndex index, IEnumerable<string>? excludes = null, bool skipHidden = false)
    {
        _index = index;
        _skipHidden = skipHidden;
        _roots = index.Roots;
        foreach (var raw in (excludes ?? Array.Empty<string>()).Select(e => e.Trim()).Where(e => e.Length > 0))
        {
            if (raw.Contains('\\') || raw.Contains('/')) _excludedPaths.Add(Path.TrimEndingDirectorySeparator(raw));
            else _excludedNames.Add(raw);
        }
        foreach (var root in _roots)
        {
            try
            {
                var watcher = new FileSystemWatcher(root)
                {
                    IncludeSubdirectories = true,
                    InternalBufferSize = 64 * 1024,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.LastWrite,
                };
                watcher.Created += (_, e) => { if (!IsIgnored(e.FullPath)) _pending.Enqueue((WatcherChangeTypes.Created, e.FullPath, null)); };
                watcher.Deleted += (_, e) => { if (!IsIgnored(e.FullPath)) _pending.Enqueue((WatcherChangeTypes.Deleted, e.FullPath, null)); };
                watcher.Changed += (_, e) => { if (!IsIgnored(e.FullPath)) _pending.Enqueue((WatcherChangeTypes.Changed, e.FullPath, null)); };
                watcher.Renamed += (_, e) =>
                {
                    bool oldIgnored = IsIgnored(e.OldFullPath), newIgnored = IsIgnored(e.FullPath);
                    if (oldIgnored && newIgnored) return;
                    if (newIgnored) _pending.Enqueue((WatcherChangeTypes.Deleted, e.OldFullPath, null));
                    else if (oldIgnored) _pending.Enqueue((WatcherChangeTypes.Created, e.FullPath, null));
                    else _pending.Enqueue((WatcherChangeTypes.Renamed, e.FullPath, e.OldFullPath));
                };
                watcher.Error += (_, e) =>
                {
                    if (IsWatchLimit(e.GetException())) OnLimitReached();
                    else Overflowed?.Invoke(this, EventArgs.Empty);
                };
                watcher.EnableRaisingEvents = true;
                _watchers.Add(watcher);
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or PlatformNotSupportedException)
            {
            }
        }
        _timer = new Timer(_ => Flush(), null, 500, 500);
    }

    /// <summary>¿El cambio está en una carpeta que no se indexa?</summary>
    public bool IsIgnored(string fullPath)
    {
        if (_excludedNames.Count == 0 && _excludedPaths.Count == 0 && !_skipHidden) return false;
        foreach (var excluded in _excludedPaths)
        {
            if (fullPath.StartsWith(excluded, StringComparison.OrdinalIgnoreCase)
                && (fullPath.Length == excluded.Length || fullPath[excluded.Length] is '\\' or '/'))
                return true;
        }
        string? root = _roots.Where(r => fullPath.StartsWith(r, StringComparison.OrdinalIgnoreCase)).OrderByDescending(r => r.Length).FirstOrDefault();
        string rest = root is null ? fullPath : fullPath[root.Length..];
        foreach (var segment in rest.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (_excludedNames.Contains(segment)) return true;
            if (_skipHidden && segment.StartsWith('.')) return true;
        }
        return false;
    }

    /// <summary>Se aplicaron cambios al índice.</summary>
    public event EventHandler? Changed;

    /// <summary>Se perdieron avisos: conviene volver a indexar.</summary>
    public event EventHandler? Overflowed;

    /// <summary>
    /// Linux no deja vigilar tantas carpetas (límite de inotify). La vigilancia se apaga para no dejar sin avisos
    /// a otros programas (editores, sincronizadores…): hay que repasar el índice de vez en cuando.
    /// </summary>
    public event EventHandler? LimitReached;

    public bool IsLimited { get; private set; }

    private void OnLimitReached()
    {
        if (IsLimited) return;
        IsLimited = true;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            foreach (var w in _watchers.ToList()) w.Dispose();
            LimitReached?.Invoke(this, EventArgs.Empty);
        });
    }

    private static bool IsWatchLimit(Exception? ex)
        => ex is IOException && ex.Message.Contains("inotify", StringComparison.OrdinalIgnoreCase);

    /// <summary>Cuántas carpetas deja vigilar Linux a cada usuario (null en otros sistemas o si no se sabe).</summary>
    public static int? LinuxWatchLimit()
    {
        if (!OperatingSystem.IsLinux()) return null;
        try { return int.TryParse(File.ReadAllText("/proc/sys/fs/inotify/max_user_watches").Trim(), out int n) ? n : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// ¿Conviene vigilar estas carpetas? En Linux cada carpeta gasta un aviso del límite, que comparten todos los
    /// programas: si se usaría más del 60 %, mejor no vigilar y repasar de vez en cuando.
    /// </summary>
    public static bool FitsWatchLimit(int folders) => LinuxWatchLimit() is not { } limit || folders <= limit * 0.6;

    private void Flush()
    {
        if (_pending.IsEmpty) return;
        int applied = 0;
        while (_pending.TryDequeue(out var change) && applied < 20_000)
        {
            try
            {
                switch (change.Type)
                {
                    case WatcherChangeTypes.Created:
                    case WatcherChangeTypes.Changed:
                        _index.AddPath(change.Path);
                        break;
                    case WatcherChangeTypes.Deleted:
                        _index.RemovePath(change.Path);
                        break;
                    case WatcherChangeTypes.Renamed:
                        _index.RenamePath(change.OldPath!, change.Path);
                        break;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
            }
            applied++;
        }
        if (applied > 0) Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        _timer.Dispose();
        foreach (var w in _watchers) w.Dispose();
        _watchers.Clear();
    }
}
