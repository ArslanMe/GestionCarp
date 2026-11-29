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

    public IndexWatcher(FileIndex index)
    {
        _index = index;
        foreach (var root in index.Roots)
        {
            try
            {
                var watcher = new FileSystemWatcher(root)
                {
                    IncludeSubdirectories = true,
                    InternalBufferSize = 64 * 1024,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.LastWrite,
                };
                watcher.Created += (_, e) => _pending.Enqueue((WatcherChangeTypes.Created, e.FullPath, null));
                watcher.Deleted += (_, e) => _pending.Enqueue((WatcherChangeTypes.Deleted, e.FullPath, null));
                watcher.Changed += (_, e) => _pending.Enqueue((WatcherChangeTypes.Changed, e.FullPath, null));
                watcher.Renamed += (_, e) => _pending.Enqueue((WatcherChangeTypes.Renamed, e.FullPath, e.OldFullPath));
                watcher.Error += (_, _) => Overflowed?.Invoke(this, EventArgs.Empty);
                watcher.EnableRaisingEvents = true;
                _watchers.Add(watcher);
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or PlatformNotSupportedException)
            {
            }
        }
        _timer = new Timer(_ => Flush(), null, 500, 500);
    }

    /// <summary>Se aplicaron cambios al índice.</summary>
    public event EventHandler? Changed;

    /// <summary>Se perdieron avisos: conviene volver a indexar.</summary>
    public event EventHandler? Overflowed;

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
