using GestionCarp.Core.Common;

namespace GestionCarp.Core.Duplicates;

public sealed class DuplicateOptions
{
    /// <summary>Tamaño mínimo en bytes (los archivos vacíos nunca se cuentan).</summary>
    public long MinSize { get; set; } = 1;
    public bool IncludeHidden { get; set; }
    public List<string> FilePatterns { get; set; } = new();
    public List<string> ExcludePatterns { get; set; } = new();

    /// <summary>Archivo donde guardar las huellas calculadas, para no volver a leer lo que no cambió (opcional).</summary>
    public string? HashCachePath { get; set; }
}

public sealed record DuplicateFile(string Path, long Size, DateTime LastModified);

/// <summary>Archivos con exactamente el mismo contenido.</summary>
public sealed class DuplicateGroup
{
    public required string Hash { get; init; }
    public required long Size { get; init; }
    public required List<DuplicateFile> Files { get; init; }

    /// <summary>Espacio que se liberaría dejando una sola copia.</summary>
    public long WastedBytes => Size * (Files.Count - 1);
}

public sealed record DuplicateProgress(string Stage, int Done, int Total);

/// <summary>
/// Busca archivos duplicados por contenido: primero agrupa por tamaño, luego compara una huella del
/// comienzo y, solo si coincide, la huella completa. Así no hace falta leer todos los archivos enteros.
/// </summary>
public static class DuplicateFinder
{
    private const long PartialBytes = 64 * 1024;

    // Huellas en paralelo: las del comienzo (lecturas cortas) con más hilos que las completas, que en discos
    // mecánicos irían peor si se leen muchos archivos grandes a la vez.
    private const int PartialParallel = 4, FullParallel = 2;

    public static List<DuplicateGroup> Find(IEnumerable<string> roots, DuplicateOptions options,
        IProgress<DuplicateProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var include = options.FilePatterns.Select(p => new WildcardPattern(p)).ToList();
        var exclude = options.ExcludePatterns.Select(p => new WildcardPattern(p)).ToList();
        var files = new Dictionary<string, FileInfo>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in roots.Where(Directory.Exists))
            Collect(new DirectoryInfo(root), options, include, exclude, files, progress, cancellationToken);

        var sameSize = files.Values
            .Where(f => f.Length >= Math.Max(1, options.MinSize))
            .GroupBy(f => f.Length)
            .Where(g => g.Count() > 1)
            .ToList();

        var cache = options.HashCachePath is { } cachePath ? HashCache.Load(cachePath) : null;
        string HashOf(FileInfo f, bool full) => cache is null
            ? FileHasher.Hash(f.FullName, full ? long.MaxValue : PartialBytes, cancellationToken)
            : cache.GetOrCompute(f.FullName, f.Length, f.LastWriteTime, full,
                () => FileHasher.Hash(f.FullName, full ? long.MaxValue : PartialBytes, cancellationToken));

        var groups = new List<DuplicateGroup>();
        try
        {
            // 1) Huella de los primeros 64 KB de todos los candidatos.
            var partial = HashAll(sameSize.SelectMany(g => g).ToList(), f => HashOf(f, full: false), PartialParallel, progress, cancellationToken);

            // 2) Huella completa solo de los que coinciden al principio (los pequeños ya se leyeron enteros).
            var needFull = new List<FileInfo>();
            var candidates = new List<(long Size, List<FileInfo> Files)>();
            foreach (var bySize in sameSize)
            {
                foreach (var same in bySize.Where(partial.ContainsKey).GroupBy(f => partial[f]).Where(g => g.Count() > 1))
                {
                    var group = same.ToList();
                    candidates.Add((bySize.Key, group));
                    if (bySize.Key > PartialBytes) needFull.AddRange(group);
                }
            }
            var full = HashAll(needFull, f => HashOf(f, full: true), FullParallel, progress, cancellationToken);

            foreach (var (size, group) in candidates)
            {
                var byHash = size <= PartialBytes
                    ? group.GroupBy(f => partial[f])
                    : group.Where(full.ContainsKey).GroupBy(f => full[f]);
                foreach (var dupes in byHash.Where(g => g.Count() > 1))
                {
                    groups.Add(new DuplicateGroup
                    {
                        Hash = dupes.Key,
                        Size = size,
                        Files = dupes
                            .OrderBy(f => f.LastWriteTime)
                            .ThenBy(f => f.FullName, NaturalStringComparer.Instance)
                            .Select(f => new DuplicateFile(f.FullName, f.Length, f.LastWriteTime))
                            .ToList(),
                    });
                }
            }
        }
        catch (AggregateException ex) when (ex.Flatten().InnerExceptions.All(e => e is OperationCanceledException))
        {
            throw new OperationCanceledException(cancellationToken);
        }
        finally
        {
            if (cache is not null && options.HashCachePath is { } cachePath2 && cache.Computed > 0)
            {
                try { cache.Save(cachePath2); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }

        return groups.OrderByDescending(g => g.WastedBytes).ThenBy(g => g.Files[0].Path, NaturalStringComparer.Instance).ToList();
    }

    /// <summary>Calcula las huellas en paralelo; los archivos que no se pueden leer se quedan fuera.</summary>
    private static Dictionary<FileInfo, string> HashAll(List<FileInfo> files, Func<FileInfo, string> hasher, int parallel,
        IProgress<DuplicateProgress>? progress, CancellationToken cancellationToken)
    {
        var hashes = new System.Collections.Concurrent.ConcurrentDictionary<FileInfo, string>();
        int done = 0;
        Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = parallel, CancellationToken = cancellationToken }, file =>
        {
            try { hashes[file] = hasher(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            int n = Interlocked.Increment(ref done);
            if (n % 50 == 0 || n == files.Count) progress?.Report(new DuplicateProgress("hash", n, files.Count));
        });
        return new Dictionary<FileInfo, string>(hashes);
    }

    private static void Collect(DirectoryInfo dir, DuplicateOptions options, List<WildcardPattern> include, List<WildcardPattern> exclude,
        Dictionary<string, FileInfo> files, IProgress<DuplicateProgress>? progress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        IEnumerable<FileSystemInfo> entries;
        try
        {
            entries = dir.EnumerateFileSystemInfos("*", new EnumerationOptions
            {
                IgnoreInaccessible = true,
                AttributesToSkip = options.IncludeHidden ? 0 : FileAttributes.Hidden | FileAttributes.System,
            }).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        foreach (var entry in entries)
        {
            if (exclude.Any(p => p.IsMatch(entry.Name))) continue;
            if (entry is DirectoryInfo sub)
            {
                if (!sub.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    Collect(sub, options, include, exclude, files, progress, ct);
            }
            else if (entry is FileInfo file && (include.Count == 0 || include.Any(p => p.IsMatch(file.Name))))
            {
                files.TryAdd(file.FullName, file);
                if (files.Count % 500 == 0) progress?.Report(new DuplicateProgress("scan", files.Count, 0));
            }
        }
    }
}
