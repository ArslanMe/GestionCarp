using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text;

namespace GestionCarp.Core.Search;

/// <summary>Columna por la que ordenar los resultados.</summary>
public enum SearchSort
{
    Name,
    Path,
    Size,
    Modified,
}

/// <summary>Datos de un elemento del índice, para mostrarlo.</summary>
public readonly record struct IndexEntry(int Id, string Name, string Folder, bool IsDirectory, long Size, DateTime Modified)
{
    public string FullPath => Path.Combine(Folder, Name);
}

public sealed record IndexProgress(int Items, string? CurrentFolder);

/// <summary>
/// Índice en memoria de nombres de archivos y carpetas (como hace Everything): permite buscar entre
/// cientos de miles de elementos en milisegundos. Guarda el orden por nombre ya calculado, se puede
/// guardar en disco y se mantiene al día aplicando los cambios que avisa el sistema.
/// </summary>
public sealed class FileIndex
{
    private const int FileVersion = 2; // 2: guarda también la fecha del último recorrido completo
    // Lecturas en paralelo (buscar, mostrar filas, guardar en disco) y escrituras exclusivas (cambios en disco):
    // así la lista de resultados no se queda esperando mientras se guarda el índice o se busca.
    private readonly ReaderWriterLockSlim _lock = new(LockRecursionPolicy.SupportsRecursion);

    private T Read<T>(Func<T> read)
    {
        _lock.EnterReadLock();
        try { return read(); }
        finally { _lock.ExitReadLock(); }
    }

    private void Write(Action write)
    {
        _lock.EnterWriteLock();
        try { write(); }
        finally { _lock.ExitWriteLock(); }
    }

    private readonly List<string> _names = new();
    private readonly List<string> _normalized = new();
    private readonly List<int> _parents = new();
    private readonly List<bool> _isDirectory = new();
    private readonly List<long> _sizes = new();
    private readonly List<long> _modified = new();
    private readonly List<bool> _deleted = new();
    private readonly Dictionary<int, List<int>> _children = new();
    private readonly List<int> _order = new(); // ids ordenados por nombre normalizado
    private readonly ConcurrentDictionary<int, string> _folderPaths = new();
    private readonly ConcurrentDictionary<int, string> _normalizedFolderPaths = new();
    private readonly List<(string Path, int Id)> _roots = new();
    private int _deletedCount;

    public FileIndex(bool ignoreAccents = true) => IgnoreAccents = ignoreAccents;

    public bool IgnoreAccents { get; }
    public DateTime Updated { get; private set; } = DateTime.Now;

    /// <summary>Cuándo se recorrió todo el disco por última vez (los repasos rápidos no la cambian).</summary>
    public DateTime LastFullScan { get; private set; } = DateTime.Now;

    public IReadOnlyList<string> Roots
    {
        get { return Read(() => _roots.Select(r => r.Path).ToList()); }
    }

    /// <summary>Carpetas vivas (incluidas las raíz).</summary>
    public int FolderCount => Read(() =>
    {
        int count = 0;
        for (int i = 0; i < _names.Count; i++) if (_isDirectory[i] && !_deleted[i]) count++;
        return count;
    });

    /// <summary>Elementos vivos (sin contar las carpetas raíz).</summary>
    public int Count
    {
        get { return Read(() => _names.Count - _deletedCount - _roots.Count); }
    }

    // =====================================================================
    // Construcción
    // =====================================================================

    public static FileIndex Build(IEnumerable<string> roots, bool includeHidden = true, bool ignoreAccents = true,
        IProgress<IndexProgress>? progress = null, CancellationToken cancellationToken = default)
        => Build(roots, Array.Empty<string>(), includeHidden, ignoreAccents, progress, cancellationToken);

    /// <param name="excludes">Carpetas a no indexar: rutas completas («C:\Windows») o nombres («node_modules»).</param>
    public static FileIndex Build(IEnumerable<string> roots, IEnumerable<string> excludes, bool includeHidden = true, bool ignoreAccents = true,
        IProgress<IndexProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var index = new FileIndex(ignoreAccents);
        var rules = new ScanRules(excludes, includeHidden);
        var options = rules.Options;

        foreach (var raw in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string root = NormalizeRoot(raw);
            if (!Directory.Exists(root)) continue;
            int rootId = index.AddRaw(root, -1, true, 0, Directory.GetLastWriteTime(root));
            index._roots.Add((root, rootId));

            var pending = new Stack<(string Path, int Id)>();
            pending.Push((root, rootId));
            while (pending.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (folder, folderId) = pending.Pop();
                IEnumerable<FileSystemInfo> entries;
                try { entries = new DirectoryInfo(folder).EnumerateFileSystemInfos("*", options); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { continue; }

                try
                {
                    foreach (var entry in entries)
                    {
                        bool isDir = entry is DirectoryInfo;
                        if (isDir && rules.Skips(entry)) continue;
                        long size = entry is FileInfo f ? SafeLength(f) : 0;
                        int id = index.AddRaw(entry.Name, folderId, isDir, size, SafeDate(entry));
                        // No se siguen accesos directos de carpeta (evita bucles).
                        if (isDir && !entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                            pending.Push((entry.FullName, id));
                        if (index._names.Count % 5000 == 0) progress?.Report(new IndexProgress(index._names.Count, folder));
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                }
            }
        }

        index.SortAll();
        index.Updated = index.LastFullScan = DateTime.Now;
        progress?.Report(new IndexProgress(index._names.Count, null));
        return index;
    }

    private static string NormalizeRoot(string path)
    {
        string full = Path.GetFullPath(path);
        return full.Length > 3 ? Path.TrimEndingDirectorySeparator(full) : full; // "C:\" se queda igual
    }

    private int AddRaw(string name, int parent, bool isDir, long size, DateTime modified)
    {
        int id = _names.Count;
        _names.Add(name);
        _normalized.Add(SearchQuery.Normalize(name, IgnoreAccents));
        _parents.Add(parent);
        _isDirectory.Add(isDir);
        _sizes.Add(size);
        _modified.Add(isDir ? FolderTicks(modified) : modified.Ticks);
        _deleted.Add(false);
        if (parent >= 0)
        {
            if (!_children.TryGetValue(parent, out var list)) _children[parent] = list = new List<int>();
            list.Add(id);
        }
        return id;
    }

    private void SortAll()
    {
        _order.Clear();
        for (int i = 0; i < _names.Count; i++)
            if (_parents[i] >= 0) _order.Add(i);
        _order.Sort(CompareByName);
    }

    private int CompareByName(int a, int b)
    {
        int c = string.CompareOrdinal(_normalized[a], _normalized[b]);
        return c != 0 ? c : a.CompareTo(b);
    }

    private static long SafeLength(FileInfo file) { try { return file.Length; } catch { return 0; } }
    private static DateTime SafeDate(FileSystemInfo info) { try { return info.LastWriteTime; } catch { return DateTime.MinValue; } }

    // =====================================================================
    // Búsqueda
    // =====================================================================

    /// <summary>Ids de los elementos que coinciden, ya ordenados por nombre.</summary>
    public int[] Search(SearchQuery query, CancellationToken cancellationToken = default)
    {
        return Read(() => Filter(_order, query, cancellationToken));
    }

    /// <summary>
    /// Busca solo entre unos resultados anteriores (búsqueda incremental: al seguir escribiendo, la lista
    /// solo puede encoger). Mantiene su orden.
    /// </summary>
    public int[] SearchWithin(IReadOnlyList<int> previous, SearchQuery query, CancellationToken cancellationToken = default)
    {
        return Read(() => Filter(previous, query, cancellationToken));
    }

    /// <summary>Filtra en paralelo, por bloques, y une los bloques en orden.</summary>
    private int[] Filter(IReadOnlyList<int> source, SearchQuery query, CancellationToken cancellationToken)
    {
        int count = source.Count;
        int chunks = count < 40_000 ? 1 : Math.Min(Environment.ProcessorCount, 16);
        var parts = new List<int>[chunks];
        int size = (count + chunks - 1) / Math.Max(1, chunks);

        void Run(int chunk)
        {
            var part = new List<int>(query.IsEmpty ? size : 256);
            var candidate = new Candidate(this);
            int end = Math.Min(count, (chunk + 1) * size);
            for (int i = chunk * size; i < end; i++)
            {
                if ((i & 0x3FFF) == 0) cancellationToken.ThrowIfCancellationRequested();
                int id = source[i];
                if (_deleted[id]) continue;
                if (!query.IsEmpty)
                {
                    candidate.Set(id);
                    if (!query.IsMatch(candidate)) continue;
                }
                part.Add(id);
            }
            parts[chunk] = part;
        }

        if (chunks == 1) Run(0);
        else Parallel.For(0, chunks, new ParallelOptions { CancellationToken = cancellationToken }, Run);

        var result = new int[parts.Sum(p => p.Count)];
        int offset = 0;
        foreach (var part in parts) { part.CopyTo(result, offset); offset += part.Count; }
        return result;
    }

    public int[] Sort(int[] ids, SearchSort sort, bool descending)
    {
        var copy = (int[])ids.Clone();
        _lock.EnterReadLock();
        try
        {
            switch (sort)
            {
                case SearchSort.Size:
                    Array.Sort(copy, (a, b) => Tie(_sizes[a].CompareTo(_sizes[b]), a, b));
                    break;
                case SearchSort.Modified:
                    Array.Sort(copy, (a, b) => Tie(_modified[a].CompareTo(_modified[b]), a, b));
                    break;
                case SearchSort.Path:
                    var paths = copy.ToDictionary(id => id, id => NormalizedFolderPath(_parents[id]));
                    Array.Sort(copy, (a, b) => Tie(string.CompareOrdinal(paths[a], paths[b]), a, b));
                    break;
                default:
                    Array.Sort(copy, CompareByName);
                    break;
            }
        }
        finally { _lock.ExitReadLock(); }
        if (descending) Array.Reverse(copy);
        return copy;
    }

    private int Tie(int c, int a, int b) => c != 0 ? c : CompareByName(a, b);

    // Accesos de bajo nivel para combinar varios índices (IndexSet).
    internal string NormalizedNameOf(int id) => Read(() => _normalized[id]);
    internal long SizeOf(int id) => Read(() => _sizes[id]);
    internal long ModifiedOf(int id) => Read(() => _modified[id]);
    internal string NormalizedFolderOf(int id) => Read(() => _parents[id] >= 0 ? NormalizedFolderPath(_parents[id]) : "");

    public IndexEntry Get(int id)
    {
        _lock.EnterReadLock();
        try
        {
            return new IndexEntry(id, _names[id], _parents[id] >= 0 ? FolderPath(_parents[id]) : "",
                _isDirectory[id], _sizes[id], new DateTime(_modified[id]));
        }
        finally { _lock.ExitReadLock(); }
    }

    /// <summary>Ruta de una carpeta del índice (con caché).</summary>
    private string FolderPath(int id)
    {
        if (_folderPaths.TryGetValue(id, out var cached)) return cached;
        int parent = _parents[id];
        string path = parent < 0 ? _names[id] : Path.Combine(FolderPath(parent), _names[id]);
        _folderPaths.TryAdd(id, path);
        return path;
    }

    private string NormalizedFolderPath(int id)
    {
        if (_normalizedFolderPaths.TryGetValue(id, out var cached)) return cached;
        // Siempre con «\» (como en Windows) para que «\carpeta\» funcione igual en cualquier sistema.
        string path = SearchQuery.Normalize(FolderPath(id), IgnoreAccents).Replace('/', '\\');
        _normalizedFolderPaths.TryAdd(id, path);
        return path;
    }

    private sealed class Candidate : ISearchCandidate
    {
        private readonly FileIndex _index;
        private int _id;
        private string? _path;

        public Candidate(FileIndex index) => _index = index;

        public void Set(int id) { _id = id; _path = null; }

        public string NormalizedName => _index._normalized[_id];
        public string Name => _index._names[_id];
        public bool IsDirectory => _index._isDirectory[_id];
        public long Size => _index._sizes[_id];
        public DateTime Modified => new(_index._modified[_id]);

        public string NormalizedPath
            => _path ??= _index.NormalizedFolderPath(_index._parents[_id]).TrimEnd('\\') + "\\" + _index._normalized[_id];
    }

    // =====================================================================
    // Cambios en disco (vigilancia)
    // =====================================================================

    /// <summary>Busca un elemento por su ruta completa. Devuelve -1 si no está.</summary>
    public int Find(string fullPath)
    {
        return Read(() => FindUnlocked(fullPath));
    }

    private int FindUnlocked(string fullPath)
    {
        string path = Path.TrimEndingDirectorySeparator(fullPath);
        var root = _roots
            .Where(r => path.StartsWith(Path.TrimEndingDirectorySeparator(r.Path), StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(r => r.Path.Length)
            .FirstOrDefault();
        if (root.Path is null) return -1;

        string rest = path[Path.TrimEndingDirectorySeparator(root.Path).Length..].TrimStart('\\', '/');
        int current = root.Id;
        if (rest.Length == 0) return current;
        foreach (var segment in rest.Split('\\', '/'))
        {
            if (!_children.TryGetValue(current, out var children)) return -1;
            int next = -1;
            foreach (int child in children)
            {
                if (!_deleted[child] && string.Equals(_names[child], segment, StringComparison.OrdinalIgnoreCase)) { next = child; break; }
            }
            if (next < 0) return -1;
            current = next;
        }
        return current;
    }

    /// <summary>Añade (o actualiza) un archivo o carpeta que acaba de aparecer, con su contenido si es carpeta.</summary>
    public void AddPath(string fullPath)
    {
        Write(() => AddPathUnlocked(fullPath, depthBudget: 50_000));
    }

    private int AddPathUnlocked(string fullPath, int depthBudget)
    {
        int existing = FindUnlocked(fullPath);
        FileSystemInfo info = Directory.Exists(fullPath) ? new DirectoryInfo(fullPath) : new FileInfo(fullPath);
        if (!info.Exists) return -1;
        if (existing >= 0)
        {
            if (info is FileInfo file) { _sizes[existing] = SafeLength(file); _modified[existing] = SafeDate(file).Ticks; }
            return existing;
        }

        string? parentPath = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(fullPath));
        if (parentPath is null) return -1;
        int parent = FindUnlocked(parentPath);
        if (parent < 0) parent = AddPathUnlocked(parentPath, depthBudget);
        if (parent < 0) return -1;

        int id = AddRaw(info.Name, parent, info is DirectoryInfo, info is FileInfo f ? SafeLength(f) : 0, SafeDate(info));
        InsertInOrder(id);
        if (info is DirectoryInfo dir && depthBudget > 0)
        {
            try
            {
                foreach (var child in dir.EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = true }))
                    if (--depthBudget > 0) AddPathUnlocked(child.FullName, depthBudget);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        Updated = DateTime.Now;
        return id;
    }

    public void RemovePath(string fullPath) => Write(() =>
    {
        {
            int id = FindUnlocked(fullPath);
            if (id >= 0 && _parents[id] >= 0) MarkDeleted(id);
            Updated = DateTime.Now;
        }
    });

    public void RenamePath(string oldPath, string newPath) => Write(() =>
    {
        {
            int id = FindUnlocked(oldPath);
            bool sameFolder = string.Equals(Path.GetDirectoryName(oldPath), Path.GetDirectoryName(newPath), StringComparison.OrdinalIgnoreCase);
            if (id < 0 || !sameFolder)
            {
                if (id >= 0) MarkDeleted(id);
                AddPathUnlocked(newPath, 50_000);
                return;
            }

            _order.Remove(id);
            _names[id] = Path.GetFileName(newPath);
            _normalized[id] = SearchQuery.Normalize(_names[id], IgnoreAccents);
            InsertInOrder(id);
            if (_isDirectory[id]) { _folderPaths.Clear(); _normalizedFolderPaths.Clear(); }
            Updated = DateTime.Now;
        }
    });

    private void MarkDeleted(int id)
    {
        if (_deleted[id]) return;
        _deleted[id] = true;
        _deletedCount++;
        if (_children.TryGetValue(id, out var children))
            foreach (int child in children) MarkDeleted(child);
        if (_isDirectory[id]) { _folderPaths.TryRemove(id, out _); _normalizedFolderPaths.TryRemove(id, out _); }
    }

    private void InsertInOrder(int id)
    {
        int position = _order.BinarySearch(id, Comparer<int>.Create(CompareByName));
        _order.Insert(position < 0 ? ~position : position, id);
    }

    // =====================================================================
    // Repaso rápido (al abrir la app con un índice guardado)
    // =====================================================================

    /// <summary>Qué cambió en un repaso rápido.</summary>
    public sealed record RefreshResult(int FoldersChecked, int FoldersChanged, int Added, int Removed)
    {
        public bool HasChanges => Added > 0 || Removed > 0;
    }

    /// <summary>Lo que se encontró en disco al volver a leer una carpeta.</summary>
    private sealed class ScannedEntry
    {
        public required string Name { get; init; }
        public bool IsDirectory { get; init; }
        public bool IsLink { get; init; }
        public long Size { get; init; }
        public DateTime Modified { get; init; }
        public List<ScannedEntry>? Children { get; set; } // solo en carpetas nuevas
    }

    /// <summary>
    /// Pone al día un índice cargado de disco sin volver a recorrerlo entero: solo se vuelven a leer las carpetas
    /// cuya fecha de modificación cambió (al crear, borrar o renombrar algo dentro, el sistema cambia esa fecha).
    /// En NTFS la fecha de una subcarpeta que da el listado de su carpeta puede ir atrasada: el primer repaso tras
    /// un recorrido completo puede releer algunas de más (sin efecto en el resultado) y a partir de ahí guarda la real.
    /// Es mucho más rápido que <see cref="Build(IEnumerable{string}, IEnumerable{string}, bool, bool, IProgress{IndexProgress}?, CancellationToken)"/>,
    /// pero no ve los archivos editados por dentro (mismo nombre, otro tamaño): para eso está el recorrido completo de vez en cuando.
    /// </summary>
    public RefreshResult Refresh(IEnumerable<string> excludes, bool includeHidden = true,
        IProgress<IndexProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var rules = new ScanRules(excludes, includeHidden);

        // 1. Las carpetas que conoce el índice (lectura rápida).
        var folders = Read(() =>
        {
            var list = new List<(int Id, string Path, long Ticks)>();
            for (int i = 0; i < _names.Count; i++)
                if (_isDirectory[i] && !_deleted[i]) list.Add((i, FolderPath(i), _modified[i]));
            return list;
        });

        // 2. Fuera del bloqueo: qué carpetas cambiaron y qué tienen ahora.
        var changed = new System.Collections.Concurrent.ConcurrentBag<(int Id, string Path, long Ticks, List<ScannedEntry> Entries)>();
        var gone = new System.Collections.Concurrent.ConcurrentBag<int>();
        int done = 0;
        Parallel.ForEach(folders, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancellationToken }, folder =>
        {
            int n = Interlocked.Increment(ref done);
            if (n % 5000 == 0) progress?.Report(new IndexProgress(n, folder.Path));
            DateTime now;
            try
            {
                var info = new DirectoryInfo(folder.Path);
                if (!info.Exists) { gone.Add(folder.Id); return; }
                now = info.LastWriteTime;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return; }
            if (now.Ticks == folder.Ticks) return;
            var entries = ScanFolder(folder.Path, rules);
            if (entries is not null) changed.Add((folder.Id, folder.Path, now.Ticks, entries));
        });

        // Las carpetas nuevas se leen enteras (aún fuera del bloqueo).
        var comparer = NameComparer;
        var known = Read(() => changed.ToDictionary(c => c.Id, c => LiveChildren(c.Id).Select(id => _names[id]).ToHashSet(comparer)));
        foreach (var (id, path, _, entries) in changed)
        {
            foreach (var entry in entries.Where(e => e.IsDirectory && !e.IsLink && !known[id].Contains(e.Name)))
            {
                cancellationToken.ThrowIfCancellationRequested();
                entry.Children = ScanTree(Path.Combine(path, entry.Name), rules, cancellationToken);
            }
        }

        // 3. Se aplica todo de una vez (escritura corta).
        int added = 0, removed = 0;
        Write(() =>
        {
            var newIds = new List<int>();
            foreach (int id in gone)
            {
                if (_deleted[id] || _parents[id] < 0) continue;
                MarkDeleted(id);
                removed++;
            }
            foreach (var (id, _, ticks, entries) in changed)
            {
                if (_deleted[id]) continue;
                var existing = new Dictionary<string, int>(comparer);
                foreach (int child in LiveChildren(id)) existing.TryAdd(_names[child], child);
                foreach (var entry in entries)
                {
                    if (existing.Remove(entry.Name, out int child))
                    {
                        if (_isDirectory[child] == entry.IsDirectory)
                        {
                            if (!entry.IsDirectory) { _sizes[child] = entry.Size; _modified[child] = entry.Modified.Ticks; }
                            continue;
                        }
                        MarkDeleted(child); // pasó de archivo a carpeta o al revés
                        removed++;
                    }
                    added += AddScanned(entry, id, newIds);
                }
                foreach (int child in existing.Values) { MarkDeleted(child); removed++; }
                _modified[id] = FolderTicks(new DateTime(ticks));
            }
            if (newIds.Count > 5_000) SortAll(); // muchos de golpe: ordenar todo es más rápido que insertar uno a uno
            else foreach (int id in newIds) InsertInOrder(id);
            if (added > 0 || removed > 0) Updated = DateTime.Now;
        });
        progress?.Report(new IndexProgress(folders.Count, null));
        return new RefreshResult(folders.Count, changed.Count, added, removed);
    }

    /// <summary>
    /// Las fechas de los archivos avanzan a saltos de unos milisegundos: si una carpeta cambió hace nada, otro cambio
    /// dentro de ella en el mismo salto no movería su fecha y el repaso no lo vería. Por eso, si es muy reciente,
    /// se guarda una diezmillonésima de segundo distinta, para que el siguiente repaso la vuelva a leer.
    /// </summary>
    private static long FolderTicks(DateTime modified)
        => DateTime.Now - modified < TimeSpan.FromSeconds(2) ? modified.Ticks - 1 : modified.Ticks;

    private static StringComparer NameComparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private IEnumerable<int> LiveChildren(int id)
        => _children.TryGetValue(id, out var children) ? children.Where(c => !_deleted[c]) : Enumerable.Empty<int>();

    private int AddScanned(ScannedEntry entry, int parent, List<int> newIds)
    {
        int id = AddRaw(entry.Name, parent, entry.IsDirectory, entry.Size, entry.Modified);
        newIds.Add(id);
        int count = 1;
        if (entry.Children is not null)
            foreach (var child in entry.Children) count += AddScanned(child, id, newIds);
        return count;
    }

    private static List<ScannedEntry>? ScanFolder(string path, ScanRules rules)
    {
        var list = new List<ScannedEntry>();
        try
        {
            foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos("*", rules.Options))
            {
                bool isDir = entry is DirectoryInfo;
                if (isDir && rules.Skips(entry)) continue;
                list.Add(new ScannedEntry
                {
                    Name = entry.Name,
                    IsDirectory = isDir,
                    IsLink = entry.Attributes.HasFlag(FileAttributes.ReparsePoint),
                    Size = entry is FileInfo f ? SafeLength(f) : 0,
                    Modified = SafeDate(entry),
                });
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
        return list;
    }

    private static List<ScannedEntry> ScanTree(string path, ScanRules rules, CancellationToken cancellationToken)
    {
        var root = ScanFolder(path, rules) ?? new List<ScannedEntry>();
        var pending = new Stack<(string Path, ScannedEntry Entry)>();
        foreach (var e in root.Where(e => e.IsDirectory && !e.IsLink)) pending.Push((Path.Combine(path, e.Name), e));
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (folder, entry) = pending.Pop();
            entry.Children = ScanFolder(folder, rules) ?? new List<ScannedEntry>();
            foreach (var e in entry.Children.Where(e => e.IsDirectory && !e.IsLink)) pending.Push((Path.Combine(folder, e.Name), e));
        }
        return root;
    }

    /// <summary>Qué se salta al recorrer: carpetas excluidas (por ruta o por nombre) y, si se pide, las ocultas.</summary>
    private sealed class ScanRules
    {
        private readonly HashSet<string> _paths = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase);

        public ScanRules(IEnumerable<string> excludes, bool includeHidden)
        {
            foreach (var raw in excludes.Select(e => e.Trim()).Where(e => e.Length > 0))
            {
                if (raw.Contains('\\') || raw.Contains('/')) _paths.Add(Path.TrimEndingDirectorySeparator(raw));
                else _names.Add(raw);
            }
            Options = new EnumerationOptions
            {
                IgnoreInaccessible = true,
                RecurseSubdirectories = false,
                ReturnSpecialDirectories = false,
                AttributesToSkip = includeHidden ? 0 : FileAttributes.Hidden | FileAttributes.System,
            };
        }

        public EnumerationOptions Options { get; }

        public bool Skips(FileSystemInfo directory) => _names.Contains(directory.Name) || _paths.Contains(directory.FullName);
    }

    // =====================================================================
    // Guardar y cargar
    // =====================================================================

    public void Save(string path)
    {
        _lock.EnterReadLock(); // guardar solo lee: se puede seguir buscando mientras tanto
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string temp = path + ".tmp";
            using (var file = File.Create(temp))
            using (var zip = new GZipStream(file, CompressionLevel.Fastest))
            using (var w = new BinaryWriter(zip, Encoding.UTF8))
            {
                // Se compactan los ids para no guardar lo borrado.
                var newIds = new int[_names.Count];
                int next = 0;
                for (int i = 0; i < _names.Count; i++) newIds[i] = _deleted[i] ? -1 : next++;

                w.Write("GCIX");
                w.Write(FileVersion);
                w.Write(IgnoreAccents);
                w.Write(Updated.Ticks);
                w.Write(LastFullScan.Ticks);
                w.Write(_roots.Count);
                foreach (var (rootPath, rootId) in _roots) { w.Write(rootPath); w.Write(newIds[rootId]); }
                w.Write(next);
                for (int i = 0; i < _names.Count; i++)
                {
                    if (_deleted[i]) continue;
                    w.Write(_parents[i] >= 0 ? newIds[_parents[i]] : -1);
                    w.Write(_isDirectory[i]);
                    w.Write(_sizes[i]);
                    w.Write(_modified[i]);
                    w.Write(_names[i]);
                }
            }
            File.Move(temp, path, overwrite: true);
        }
        finally { _lock.ExitReadLock(); }
    }

    /// <summary>Carga un índice guardado. Devuelve null si no existe o no es válido.</summary>
    public static FileIndex? Load(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            using var file = File.OpenRead(path);
            using var zip = new GZipStream(file, CompressionMode.Decompress);
            using var r = new BinaryReader(zip, Encoding.UTF8);
            if (r.ReadString() != "GCIX") return null;
            int version = r.ReadInt32();
            if (version is < 1 or > FileVersion) return null;
            var index = new FileIndex(r.ReadBoolean()) { Updated = new DateTime(r.ReadInt64()) };
            // Los índices antiguos no sabían cuándo fue el último recorrido completo: se hará uno.
            index.LastFullScan = version >= 2 ? new DateTime(r.ReadInt64()) : DateTime.MinValue;
            int rootCount = r.ReadInt32();
            var roots = new List<(string, int)>();
            for (int i = 0; i < rootCount; i++) roots.Add((r.ReadString(), r.ReadInt32()));
            int count = r.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                int parent = r.ReadInt32();
                bool isDir = r.ReadBoolean();
                long size = r.ReadInt64();
                long ticks = r.ReadInt64();
                string name = r.ReadString();
                index.AddRaw(name, parent, isDir, size, new DateTime(ticks));
            }
            index._roots.AddRange(roots);
            index.SortAll();
            return index;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or EndOfStreamException or ArgumentException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
