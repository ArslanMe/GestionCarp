using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GestionCarp.Core.Search;

namespace GestionCarp.App.Services;

/// <summary>
/// Índice de búsqueda de toda la aplicación: lo carga del disco (al instante), lo actualiza en segundo plano,
/// lo mantiene al día con los avisos de Windows y lo guarda al cerrar.
/// </summary>
public static class SearchIndexService
{
    private static readonly string IndexPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GestionCarp", "indice-busqueda.bin");

    private static IndexWatcher? _watcher;
    private static CancellationTokenSource? _buildCts;
    private static bool _dirty;
    private static bool _started;

    public static FileIndex? Index { get; private set; }
    public static bool IsBuilding { get; private set; }
    public static int BuildProgress { get; private set; }
    public static string? BuildFolder { get; private set; }

    /// <summary>Hay un índice nuevo, ha avanzado la creación o se aplicaron cambios del disco.</summary>
    public static event EventHandler? Changed;

    /// <summary>Carpetas del sistema que no merece la pena indexar (se pueden cambiar en «Ubicaciones»).</summary>
    public static IReadOnlyList<string> DefaultExcludes()
    {
        string Special(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
        return new[]
            {
                Special(Environment.SpecialFolder.Windows),
                Special(Environment.SpecialFolder.ProgramFiles),
                Special(Environment.SpecialFolder.ProgramFilesX86),
                Special(Environment.SpecialFolder.CommonApplicationData),
                Path.Combine(Special(Environment.SpecialFolder.UserProfile), "AppData"),
                "$Recycle.Bin", "System Volume Information", "$WinREAgent", "node_modules", ".git",
            }
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Por defecto, todas las unidades fijas (como Everything).</summary>
    public static IReadOnlyList<string> DefaultRoots()
        => DriveInfo.GetDrives()
            .Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
            .Select(d => d.RootDirectory.FullName)
            .ToList();

    public static IReadOnlyList<string> Roots => App.Settings.SearchRoots is { Count: > 0 } roots ? roots : DefaultRoots();
    public static IReadOnlyList<string> Excludes => App.Settings.SearchExcludes ?? DefaultExcludes();

    /// <summary>Prepara el índice: lo carga si estaba guardado y luego lo actualiza en segundo plano.</summary>
    public static async Task StartAsync()
    {
        if (_started) return;
        _started = true;
        var roots = Roots;
        var cached = await Task.Run(() => FileIndex.Load(IndexPath));
        if (cached is not null && cached.Roots.Select(Normalize).OrderBy(r => r)
                .SequenceEqual(roots.Select(Normalize).OrderBy(r => r), StringComparer.OrdinalIgnoreCase))
        {
            Use(cached);
        }
        // Al arrancar se actualiza siempre (los cambios hechos con la aplicación cerrada no se vieron).
        _ = RebuildAsync();
    }

    public static bool HasStarted => _started;

    /// <summary>Vuelve a crear el índice desde cero, sin dejar de usar el anterior mientras tanto.</summary>
    public static async Task RebuildAsync()
    {
        _buildCts?.Cancel();
        var cts = _buildCts = new CancellationTokenSource();
        IsBuilding = true;
        BuildProgress = 0;
        Changed?.Invoke(null, EventArgs.Empty);

        var roots = Roots.ToList();
        var excludes = Excludes.ToList();
        var progress = new Progress<IndexProgress>(p =>
        {
            if (cts.IsCancellationRequested) return;
            BuildProgress = p.Items;
            BuildFolder = p.CurrentFolder;
            Changed?.Invoke(null, EventArgs.Empty);
        });

        try
        {
            var index = await Task.Factory.StartNew(() =>
            {
                Thread.CurrentThread.Priority = ThreadPriority.BelowNormal; // que no entorpezca el uso del equipo
                return FileIndex.Build(roots, excludes, includeHidden: true, ignoreAccents: true, progress, cts.Token);
            }, cts.Token, TaskCreationOptions.LongRunning, TaskScheduler.Default);

            if (cts.IsCancellationRequested) return;
            Use(index);
            await Task.Run(() => SafeSave(index));
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (ReferenceEquals(_buildCts, cts))
            {
                IsBuilding = false;
                Changed?.Invoke(null, EventArgs.Empty);
            }
        }
    }

    private static void Use(FileIndex index)
    {
        _watcher?.Dispose();
        Index = index;
        _dirty = false;
        _watcher = new IndexWatcher(index);
        _watcher.Changed += (_, _) => { _dirty = true; Changed?.Invoke(null, EventArgs.Empty); };
        _watcher.Overflowed += (_, _) => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => _ = RebuildAsync());
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Al cerrar: guarda los cambios aplicados desde la última vez.</summary>
    public static void SaveIfNeeded()
    {
        if (_dirty && Index is { } index) SafeSave(index);
    }

    private static void SafeSave(FileIndex index)
    {
        try { index.Save(IndexPath); _dirty = false; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static string Normalize(string path) => Path.GetFullPath(path).TrimEnd('\\', '/');
}
