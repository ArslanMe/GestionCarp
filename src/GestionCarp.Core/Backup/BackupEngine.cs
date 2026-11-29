using GestionCarp.Core.Common;

namespace GestionCarp.Core.Backup;

/// <summary>
/// Una copia de seguridad: una carpeta que se copia a otra de un disco externo. El disco se reconoce por su
/// nombre (etiqueta) y su tamaño, así da igual la letra que Windows le asigne al conectarlo.
/// </summary>
public sealed class BackupJob
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public string Source { get; set; } = "";

    /// <summary>Etiqueta del disco de destino («Copias», «Seagate»…).</summary>
    public string TargetLabel { get; set; } = "";

    /// <summary>Tamaño total del disco de destino (para distinguir discos con la misma etiqueta).</summary>
    public long TargetDiskSize { get; set; }

    /// <summary>Carpeta dentro del disco, sin la letra: «Copias\Fotos».</summary>
    public string TargetFolder { get; set; } = "";

    /// <summary>Copiar sola en cuanto se conecta el disco.</summary>
    public bool RunOnConnect { get; set; } = true;

    /// <summary>Lo borrado en el origen (y las versiones anteriores) se guarda aparte en el disco en vez de perderse.</summary>
    public bool MirrorDeletes { get; set; } = true;

    /// <summary>Nombres o patrones a no copiar, separados por «;».</summary>
    public string Excludes { get; set; } = "Thumbs.db; desktop.ini; *.tmp; ~$*";

    public DateTime? LastRun { get; set; }
    public string? LastResult { get; set; }
}

public enum BackupActionKind
{
    /// <summary>Nuevo en el origen: se copia.</summary>
    Copy,
    /// <summary>Cambió en el origen: se copia encima (la versión anterior se guarda aparte).</summary>
    Update,
    /// <summary>Ya no está en el origen: se aparta a la carpeta de borrados del disco.</summary>
    Archive,
}

public sealed record BackupAction(BackupActionKind Kind, string RelativePath, long Size);

public sealed class BackupPlan
{
    public List<BackupAction> Actions { get; } = new();
    public int Unchanged { get; set; }
    public long BytesToCopy => Actions.Where(a => a.Kind != BackupActionKind.Archive).Sum(a => a.Size);
    public int Count(BackupActionKind kind) => Actions.Count(a => a.Kind == kind);
    public bool IsEmpty => Actions.Count == 0;
}

public sealed record BackupProgress(long BytesDone, long BytesTotal, int FilesDone, int FilesTotal, string Current);

public sealed class BackupResult
{
    public int Copied { get; set; }
    public int Updated { get; set; }
    public int Archived { get; set; }
    public long Bytes { get; set; }
    public List<(string Path, string Error)> Failed { get; } = new();
    public bool Cancelled { get; set; }
}

public static class BackupEngine
{
    /// <summary>Carpeta del disco donde se guardan lo borrado y las versiones anteriores, por fecha.</summary>
    public const string ArchiveFolder = "_GestionCarp_borrados";

    private const string TempSuffix = ".gctmp";

    /// <summary>Busca el disco de la copia entre los conectados: (raíz, etiqueta, tamaño). Devuelve la carpeta de destino.</summary>
    public static string? ResolveTarget(BackupJob job, IEnumerable<(string Root, string Label, long Size)> drives)
    {
        foreach (var (root, label, size) in drives)
            if (string.Equals(label, job.TargetLabel, StringComparison.OrdinalIgnoreCase) && size == job.TargetDiskSize)
                return Path.Combine(root, job.TargetFolder);
        return null;
    }

    /// <summary>Qué hay que hacer para que el destino quede igual que el origen. No toca nada.</summary>
    public static BackupPlan Plan(string source, string target, string excludes, bool mirrorDeletes, CancellationToken cancellationToken = default)
    {
        var plan = new BackupPlan();
        var patterns = WildcardPattern.ParseList(excludes);
        var sourceFiles = List(source, patterns, skipArchive: false, cancellationToken);
        var targetFiles = Directory.Exists(target) ? List(target, patterns, skipArchive: true, cancellationToken) : new Dictionary<string, FileInfo>();

        foreach (var (relative, file) in sourceFiles.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (!targetFiles.TryGetValue(relative, out var copy))
                plan.Actions.Add(new BackupAction(BackupActionKind.Copy, relative, file.Length));
            // Mismo tamaño y misma fecha (±2 s, lo que guardan los discos FAT/exFAT): ya está copiado.
            else if (copy.Length != file.Length || Math.Abs((file.LastWriteTimeUtc - copy.LastWriteTimeUtc).TotalSeconds) > 2)
                plan.Actions.Add(new BackupAction(BackupActionKind.Update, relative, file.Length));
            else
                plan.Unchanged++;
        }
        if (mirrorDeletes)
            foreach (var (relative, copy) in targetFiles.Where(t => !sourceFiles.ContainsKey(t.Key)).OrderBy(t => t.Key, StringComparer.OrdinalIgnoreCase))
                plan.Actions.Add(new BackupAction(BackupActionKind.Archive, relative, copy.Length));
        return plan;
    }

    private static Dictionary<string, FileInfo> List(string root, List<WildcardPattern> excludes, bool skipArchive, CancellationToken ct)
    {
        var result = new Dictionary<string, FileInfo>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(root));
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = pending.Pop();
            IEnumerable<FileSystemInfo> entries;
            try
            {
                entries = dir.EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System }).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            foreach (var entry in entries)
            {
                if (excludes.Any(p => p.IsMatch(entry.Name))) continue;
                if (entry is DirectoryInfo sub)
                {
                    if (skipArchive && sub.Parent is not null && string.Equals(Path.TrimEndingDirectorySeparator(sub.Parent.FullName), Path.TrimEndingDirectorySeparator(root), StringComparison.OrdinalIgnoreCase)
                        && sub.Name.Equals(ArchiveFolder, StringComparison.OrdinalIgnoreCase)) continue;
                    if ((sub.Attributes & FileAttributes.ReparsePoint) == 0) pending.Push(sub);
                }
                else if (entry is FileInfo file && !file.Name.EndsWith(TempSuffix, StringComparison.OrdinalIgnoreCase))
                {
                    result[Path.GetRelativePath(root, file.FullName)] = file;
                }
            }
        }
        return result;
    }

    /// <summary>Hace la copia. Cada archivo se copia a un temporal y luego se coloca, así nunca queda uno a medias.</summary>
    public static BackupResult Execute(BackupPlan plan, string source, string target, DateTime now,
        IProgress<BackupProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var result = new BackupResult();
        long total = plan.BytesToCopy, done = 0;
        int files = 0;
        string archiveRoot = Path.Combine(target, ArchiveFolder, now.ToString("yyyy-MM-dd HH.mm"));

        foreach (var action in plan.Actions)
        {
            if (cancellationToken.IsCancellationRequested) { result.Cancelled = true; break; }
            string from = Path.Combine(source, action.RelativePath);
            string to = Path.Combine(target, action.RelativePath);
            progress?.Report(new BackupProgress(done, total, files, plan.Actions.Count, action.RelativePath));
            try
            {
                switch (action.Kind)
                {
                    case BackupActionKind.Archive:
                        MoveAside(to, Path.Combine(archiveRoot, action.RelativePath));
                        result.Archived++;
                        break;
                    case BackupActionKind.Copy or BackupActionKind.Update:
                        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                        string temp = to + TempSuffix;
                        File.Copy(from, temp, overwrite: true);
                        if (action.Kind == BackupActionKind.Update && File.Exists(to))
                            MoveAside(to, Path.Combine(archiveRoot, action.RelativePath));
                        File.Move(temp, to, overwrite: true);
                        result.Bytes += action.Size;
                        if (action.Kind == BackupActionKind.Copy) result.Copied++; else result.Updated++;
                        done += action.Size;
                        break;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                result.Failed.Add((action.RelativePath, ex.Message));
                try { File.Delete(to + TempSuffix); } catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
            }
            files++;
        }
        progress?.Report(new BackupProgress(done, total, files, plan.Actions.Count, ""));
        return result;
    }

    private static void MoveAside(string file, string destination)
    {
        if (!File.Exists(file)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.Move(file, destination, overwrite: true);
    }
}
