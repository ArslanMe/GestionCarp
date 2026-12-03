using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using GestionCarp.Core.Search;

namespace GestionCarp.App.Services;

/// <summary>
/// Índice de búsqueda de toda la aplicación, con un índice por unidad (o carpeta):
/// se carga del disco al instante, se actualiza en segundo plano, se mantiene al día con los avisos de Windows
/// y detecta las memorias USB y discos externos que se conectan o desconectan.
/// </summary>
public static class SearchIndexService
{
    private sealed class Part
    {
        public required string Root { get; init; }
        public required string CachePath { get; init; }
        public bool Removable { get; init; }
        public FileIndex? Index { get; set; }
        public IndexWatcher? Watcher { get; set; }
        public DateTime LastOverflowBuild { get; set; }
        public bool Dirty { get; set; }
    }

    private static readonly string CacheFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GestionCarp", "indices");

    private static readonly Dictionary<string, Part> Parts = new(StringComparer.OrdinalIgnoreCase);
    private static readonly SemaphoreSlim BuildLock = new(1, 1);
    private static DispatcherTimer? _driveTimer;
    private static int _pendingBuilds;

    public static IndexSet? Index { get; private set; }
    public static bool HasStarted { get; private set; }
    public static bool IsBuilding => _pendingBuilds > 0;
    public static int BuildProgress { get; private set; }
    public static string? BuildingRoot { get; private set; }

    /// <summary>Cambió el índice (nueva unidad, actualización, avance o cambios en disco).</summary>
    public static event EventHandler? Changed;

    /// <summary>Se conectó o desconectó una unidad (raíz, conectada).</summary>
    public static event EventHandler<(string Root, bool Connected)>? DriveChanged;

    // ---------- Qué se indexa ----------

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

    /// <summary>Unidades fijas conectadas (incluye los discos duros externos USB, que Windows ve como fijos).</summary>
    public static IReadOnlyList<string> FixedDrives() => Drives(DriveType.Fixed);

    /// <summary>Memorias USB y tarjetas de memoria conectadas.</summary>
    public static IReadOnlyList<string> RemovableDrives() => Drives(DriveType.Removable);

    private static IReadOnlyList<string> Drives(DriveType type)
    {
        try
        {
            return DriveInfo.GetDrives()
                .Where(d => d.DriveType == type && SafeReady(d))
                .Select(d => d.RootDirectory.FullName)
                .ToList();
        }
        catch (IOException)
        {
            return Array.Empty<string>();
        }
    }

    private static bool SafeReady(DriveInfo drive)
    {
        try { return drive.IsReady; } catch { return false; }
    }

    /// <summary>Lo elegido en «Ubicaciones» (o todas las unidades fijas), más las USB conectadas si está activado.</summary>
    public static IReadOnlyList<(string Root, bool Removable)> DesiredRoots()
    {
        var roots = new List<(string, bool)>();
        var main = App.Settings.SearchRoots is { Count: > 0 } custom ? custom : FixedDrives();
        roots.AddRange(main.Where(Directory.Exists).Select(r => (r, false)));
        if (App.Settings.SearchRemovable)
            roots.AddRange(RemovableDrives().Select(r => (r, true)));
        return roots.DistinctBy(r => Normalize(r.Item1), StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static IReadOnlyList<string> Excludes => App.Settings.SearchExcludes ?? DefaultExcludes();

    /// <summary>Unidades indexadas, marcando las extraíbles: «C:\, D:\, E:\ (USB)».</summary>
    public static string RootsDescription(string usbLabel)
        => string.Join(", ", Parts.Values.Where(p => p.Index is not null).Select(p => p.Removable ? $"{p.Root} {usbLabel}" : p.Root));

    // ---------- Ciclo de vida ----------

    public static Task StartAsync()
    {
        if (HasStarted) return Task.CompletedTask;
        HasStarted = true;
        Sync(refreshAll: true);
        // Cada 3 segundos se mira si se conectó o desconectó alguna unidad.
        _driveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _driveTimer.Tick += (_, _) => Sync(refreshAll: false);
        _driveTimer.Start();
        return Task.CompletedTask;
    }

    /// <summary>Vuelve a indexar todo (botón «Reindexar» o cambio de ubicaciones).</summary>
    public static Task RebuildAsync()
    {
        if (!HasStarted) return StartAsync();
        Sync(refreshAll: true);
        return Task.CompletedTask;
    }

    /// <summary>Ajusta las partes a las unidades que tocan y programa las actualizaciones.</summary>
    private static void Sync(bool refreshAll)
    {
        var desired = DesiredRoots();
        var desiredRoots = new HashSet<string>(desired.Select(d => Normalize(d.Root)), StringComparer.OrdinalIgnoreCase);
        bool changed = false;

        foreach (var part in Parts.Values.Where(p => !desiredRoots.Contains(Normalize(p.Root))).ToList())
        {
            // Unidad desconectada (o quitada de «Ubicaciones»): sus archivos dejan de salir.
            part.Watcher?.Dispose();
            if (part.Dirty && part.Index is not null) SafeSave(part.Index, part.CachePath);
            Parts.Remove(part.Root);
            changed = true;
            if (part.Removable) DriveChanged?.Invoke(null, (part.Root, false));
        }

        foreach (var (root, removable) in desired)
        {
            if (Parts.TryGetValue(root, out var existing))
            {
                if (refreshAll) _ = BuildAsync(existing);
                continue;
            }
            var part = new Part { Root = root, Removable = removable, CachePath = CachePathFor(root, removable) };
            Parts[root] = part;
            changed = true;
            if (removable) DriveChanged?.Invoke(null, (root, true));
            _ = LoadThenBuildAsync(part);
        }

        if (changed) UpdateSnapshot();
    }

    private static async Task LoadThenBuildAsync(Part part)
    {
        var cached = await Task.Run(() => FileIndex.Load(part.CachePath));
        if (cached is not null && cached.Roots.Count == 1
            && string.Equals(Normalize(cached.Roots[0]), Normalize(part.Root), StringComparison.OrdinalIgnoreCase)
            && Parts.ContainsKey(part.Root))
        {
            Use(part, cached);
            // Al abrir solo se repasan las carpetas que cambiaron con la app cerrada o la unidad desconectada;
            // el recorrido completo (que también ve los archivos editados por dentro) se hace cada pocos días.
            if (DateTime.Now - cached.LastFullScan < FullScanEvery)
            {
                await RefreshAsync(part, cached);
                return;
            }
        }
        await BuildAsync(part);
    }

    /// <summary>Cada cuánto se recorre toda la unidad.</summary>
    public static readonly TimeSpan FullScanEvery = TimeSpan.FromDays(3);

    private static async Task RefreshAsync(Part part, FileIndex index)
    {
        Interlocked.Increment(ref _pendingBuilds);
        Changed?.Invoke(null, EventArgs.Empty);
        await BuildLock.WaitAsync(); // de una en una, para no saturar los discos
        try
        {
            if (!Parts.ContainsKey(part.Root) || !ReferenceEquals(part.Index, index)) return;
            BuildingRoot = part.Root;
            BuildProgress = 0;
            var excludes = Excludes.ToList();
            var progress = new Progress<IndexProgress>(p =>
            {
                BuildProgress = p.Items;
                Changed?.Invoke(null, EventArgs.Empty);
            });
            var result = await Task.Factory.StartNew(() =>
            {
                Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
                return index.Refresh(excludes, includeHidden: true, progress);
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            if (result.HasChanges) await Task.Run(() => SafeSave(index, part.CachePath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Unidad retirada a mitad: se ignora, el siguiente repaso la quitará.
        }
        finally
        {
            BuildingRoot = null;
            BuildLock.Release();
            Interlocked.Decrement(ref _pendingBuilds);
            Changed?.Invoke(null, EventArgs.Empty);
        }
    }

    private static async Task BuildAsync(Part part)
    {
        Interlocked.Increment(ref _pendingBuilds);
        Changed?.Invoke(null, EventArgs.Empty);
        await BuildLock.WaitAsync(); // de una en una, para no saturar los discos
        try
        {
            if (!Parts.ContainsKey(part.Root)) return; // se desconectó mientras esperaba
            BuildingRoot = part.Root;
            BuildProgress = 0;
            var excludes = Excludes.ToList();
            var progress = new Progress<IndexProgress>(p =>
            {
                BuildProgress = p.Items;
                Changed?.Invoke(null, EventArgs.Empty);
            });

            var index = await Task.Factory.StartNew(() =>
            {
                Thread.CurrentThread.Priority = ThreadPriority.BelowNormal; // que no entorpezca el uso del equipo
                return FileIndex.Build(new[] { part.Root }, excludes, includeHidden: true, ignoreAccents: true, progress);
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

            if (!Parts.ContainsKey(part.Root)) return;
            Use(part, index);
            await Task.Run(() => SafeSave(index, part.CachePath));
            part.Dirty = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Unidad retirada a mitad: se ignora, el siguiente repaso la quitará.
        }
        finally
        {
            BuildingRoot = null;
            BuildLock.Release();
            Interlocked.Decrement(ref _pendingBuilds);
            Changed?.Invoke(null, EventArgs.Empty);
        }
    }

    private static void Use(Part part, FileIndex index)
    {
        part.Watcher?.Dispose();
        part.Index = index;
        part.Dirty = false;
        part.Watcher = new IndexWatcher(index, Excludes);
        part.Watcher.Changed += (_, _) =>
        {
            part.Dirty = true;
            Application.Current?.Dispatcher.BeginInvoke(() => Changed?.Invoke(null, EventArgs.Empty));
        };
        part.Watcher.Overflowed += (_, _) => Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            // Se perdieron avisos (mucha actividad en el disco): basta un repaso rápido de las carpetas que
            // cambiaron, como mucho uno por minuto, en vez de recorrer toda la unidad.
            if (DateTime.Now - part.LastOverflowBuild < TimeSpan.FromMinutes(1)) { part.Dirty = true; return; }
            part.LastOverflowBuild = DateTime.Now;
            if (part.Index is { } current) _ = RefreshAsync(part, current);
        });
        UpdateSnapshot();
    }

    private static void UpdateSnapshot()
    {
        var ready = Parts.Values.Where(p => p.Index is not null).OrderBy(p => p.Root, StringComparer.OrdinalIgnoreCase).Select(p => p.Index!).ToList();
        Index = ready.Count == 0 ? null : new IndexSet(ready);
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Al cerrar: guarda los cambios aplicados desde la última vez.</summary>
    public static void SaveIfNeeded()
    {
        foreach (var part in Parts.Values.Where(p => p.Dirty && p.Index is not null))
            SafeSave(part.Index!, part.CachePath);
    }

    private static void SafeSave(FileIndex index, string path)
    {
        try { index.Save(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Archivo de caché de cada unidad. En las extraíbles se incluye la etiqueta y el tamaño del volumen,
    /// para no confundir dos memorias USB que reciban la misma letra.
    /// </summary>
    private static string CachePathFor(string root, bool removable)
    {
        string key = Normalize(root);
        if (removable)
        {
            try
            {
                var drive = new DriveInfo(root);
                key += "|" + drive.VolumeLabel + "|" + drive.TotalSize;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key.ToLowerInvariant())))[..20];
        return Path.Combine(CacheFolder, hash + ".bin");
    }

    private static string Normalize(string path)
    {
        try { return Path.GetFullPath(path).TrimEnd('\\', '/'); }
        catch (ArgumentException) { return path; }
    }
}
