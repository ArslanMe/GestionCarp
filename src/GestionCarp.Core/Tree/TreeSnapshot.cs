using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace GestionCarp.Core.Tree;

/// <summary>Un elemento guardado en una instantánea (ruta relativa a la carpeta analizada).</summary>
public readonly record struct SnapshotEntry(string RelativePath, bool IsDirectory, long Size, DateTime Modified);

/// <summary>Datos de cabecera de una instantánea (se leen sin cargar toda la lista).</summary>
public sealed record SnapshotHeader(string RootPath, DateTime Taken, long TotalSize, int FileCount, int FolderCount, bool IncludesFiles, int MaxDepth)
{
    /// <summary>Archivo en disco (cuando se lee de un almacén).</summary>
    public string? FilePath { get; init; }
}

/// <summary>
/// «Foto» de una carpeta en un momento dado: qué había y cuánto ocupaba. Se guarda comprimida para poder
/// comparar más adelante qué creció, qué es nuevo y qué se borró.
/// </summary>
public sealed class TreeSnapshot
{
    private const string Magic = "GCSNAP1";

    public TreeSnapshot(SnapshotHeader header, IEnumerable<SnapshotEntry> entries)
    {
        Header = header;
        foreach (var entry in entries) Entries[entry.RelativePath] = entry;
    }

    public SnapshotHeader Header { get; }
    public Dictionary<string, SnapshotEntry> Entries { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="includesFiles">El análisis incluía archivos (si no, solo hay carpetas).</param>
    public static TreeSnapshot FromTree(TreeNode root, bool includesFiles, int maxDepth, DateTime taken)
    {
        var entries = new List<SnapshotEntry>(root.FileCount + root.FolderCount);
        void Walk(TreeNode node, string relative)
        {
            foreach (var child in node.Children)
            {
                string path = relative.Length == 0 ? child.Name : relative + Path.DirectorySeparatorChar + child.Name;
                entries.Add(new SnapshotEntry(path, child.IsDirectory, child.Size, child.LastModified));
                if (child.IsDirectory) Walk(child, path);
            }
        }
        Walk(root, "");
        var header = new SnapshotHeader(root.FullPath, taken, root.Size, root.FileCount, root.FolderCount, includesFiles, maxDepth);
        return new TreeSnapshot(header, entries);
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + ".tmp";
        using (var file = File.Create(temp))
        using (var zip = new GZipStream(file, CompressionLevel.Optimal))
        using (var w = new BinaryWriter(zip, Encoding.UTF8))
        {
            WriteHeader(w, Header);
            w.Write(Entries.Count);
            foreach (var e in Entries.Values)
            {
                w.Write(e.RelativePath);
                w.Write(e.IsDirectory);
                w.Write(e.Size);
                w.Write(e.Modified.Ticks);
            }
        }
        File.Move(temp, path, overwrite: true);
    }

    public static TreeSnapshot Load(string path)
    {
        using var file = File.OpenRead(path);
        using var zip = new GZipStream(file, CompressionMode.Decompress);
        using var r = new BinaryReader(zip, Encoding.UTF8);
        var header = ReadHeader(r) with { FilePath = path };
        int count = r.ReadInt32();
        var entries = new List<SnapshotEntry>(count);
        for (int i = 0; i < count; i++)
            entries.Add(new SnapshotEntry(r.ReadString(), r.ReadBoolean(), r.ReadInt64(), new DateTime(r.ReadInt64())));
        return new TreeSnapshot(header, entries);
    }

    public static SnapshotHeader LoadHeader(string path)
    {
        using var file = File.OpenRead(path);
        using var zip = new GZipStream(file, CompressionMode.Decompress);
        using var r = new BinaryReader(zip, Encoding.UTF8);
        return ReadHeader(r) with { FilePath = path };
    }

    private static void WriteHeader(BinaryWriter w, SnapshotHeader h)
    {
        w.Write(Magic);
        w.Write(h.RootPath);
        w.Write(h.Taken.Ticks);
        w.Write(h.TotalSize);
        w.Write(h.FileCount);
        w.Write(h.FolderCount);
        w.Write(h.IncludesFiles);
        w.Write(h.MaxDepth);
    }

    private static SnapshotHeader ReadHeader(BinaryReader r)
    {
        if (r.ReadString() != Magic) throw new InvalidDataException("Not a GestionCarp snapshot");
        return new SnapshotHeader(r.ReadString(), new DateTime(r.ReadInt64()), r.ReadInt64(), r.ReadInt32(), r.ReadInt32(), r.ReadBoolean(), r.ReadInt32());
    }
}

public enum ChangeKind
{
    Added,
    Removed,
    Grown,
    Shrunk,
    /// <summary>Mismo tamaño, pero modificado (otra fecha).</summary>
    Modified,
}

/// <summary>Un cambio entre dos instantáneas.</summary>
public sealed record SnapshotChange(string RelativePath, bool IsDirectory, ChangeKind Kind, long OldSize, long NewSize)
{
    public long Delta => NewSize - OldSize;
}

/// <summary>Resumen de los cambios: cuántos archivos nuevos, borrados y cambiados, y cuánto supone.</summary>
public sealed record SnapshotSummary(int Added, long AddedBytes, int Removed, long RemovedBytes, int Changed, long ChangedBytes, long NetDelta);

public static class SnapshotDiff
{
    /// <summary>Compara dos instantáneas de la misma carpeta (de la antigua a la nueva).</summary>
    public static List<SnapshotChange> Compare(TreeSnapshot older, TreeSnapshot newer)
    {
        var changes = new List<SnapshotChange>();
        foreach (var (path, now) in newer.Entries)
        {
            if (!older.Entries.TryGetValue(path, out var before))
            {
                changes.Add(new SnapshotChange(path, now.IsDirectory, ChangeKind.Added, 0, now.Size));
                continue;
            }
            if (before.IsDirectory != now.IsDirectory)
            {
                changes.Add(new SnapshotChange(path, before.IsDirectory, ChangeKind.Removed, before.Size, 0));
                changes.Add(new SnapshotChange(path, now.IsDirectory, ChangeKind.Added, 0, now.Size));
                continue;
            }
            if (now.Size > before.Size) changes.Add(new SnapshotChange(path, now.IsDirectory, ChangeKind.Grown, before.Size, now.Size));
            else if (now.Size < before.Size) changes.Add(new SnapshotChange(path, now.IsDirectory, ChangeKind.Shrunk, before.Size, now.Size));
            else if (!now.IsDirectory && Math.Abs((now.Modified - before.Modified).TotalSeconds) > 2)
                changes.Add(new SnapshotChange(path, false, ChangeKind.Modified, before.Size, now.Size));
        }
        foreach (var (path, before) in older.Entries)
            if (!newer.Entries.ContainsKey(path))
                changes.Add(new SnapshotChange(path, before.IsDirectory, ChangeKind.Removed, before.Size, 0));

        // Lo que más cambió el espacio, primero.
        changes.Sort((a, b) =>
        {
            int c = Math.Abs(b.Delta).CompareTo(Math.Abs(a.Delta));
            return c != 0 ? c : string.Compare(a.RelativePath, b.RelativePath, StringComparison.OrdinalIgnoreCase);
        });
        return changes;
    }

    /// <summary>Resumen contando solo archivos (las carpetas repetirían lo mismo).</summary>
    public static SnapshotSummary Summarize(IEnumerable<SnapshotChange> changes, TreeSnapshot older, TreeSnapshot newer)
    {
        int added = 0, removed = 0, changed = 0;
        long addedBytes = 0, removedBytes = 0, changedBytes = 0;
        foreach (var c in changes.Where(c => !c.IsDirectory))
        {
            switch (c.Kind)
            {
                case ChangeKind.Added: added++; addedBytes += c.NewSize; break;
                case ChangeKind.Removed: removed++; removedBytes += c.OldSize; break;
                default: changed++; changedBytes += c.Delta; break;
            }
        }
        return new SnapshotSummary(added, addedBytes, removed, removedBytes, changed, changedBytes, newer.Header.TotalSize - older.Header.TotalSize);
    }
}

/// <summary>Instantáneas guardadas en disco, una carpeta por cada carpeta analizada.</summary>
public sealed class SnapshotStore
{
    private readonly string _baseFolder;

    public SnapshotStore(string baseFolder) => _baseFolder = baseFolder;

    public string FolderFor(string rootPath)
    {
        string normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath)).ToUpperInvariant();
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))[..16];
        return Path.Combine(_baseFolder, hash);
    }

    /// <summary>Las instantáneas de una carpeta, la más reciente primero.</summary>
    public List<SnapshotHeader> List(string rootPath)
    {
        string folder = FolderFor(rootPath);
        var list = new List<SnapshotHeader>();
        if (!Directory.Exists(folder)) return list;
        foreach (var file in Directory.EnumerateFiles(folder, "*.snap"))
        {
            try { list.Add(TreeSnapshot.LoadHeader(file)); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or EndOfStreamException or UnauthorizedAccessException) { }
        }
        return list.OrderByDescending(h => h.Taken).ToList();
    }

    /// <summary>Guarda la instantánea y borra las más antiguas si hay más de <paramref name="keep"/>.</summary>
    public string Save(TreeSnapshot snapshot, int keep = 20)
    {
        string folder = FolderFor(snapshot.Header.RootPath);
        string path = Path.Combine(folder, snapshot.Header.Taken.ToString("yyyyMMdd-HHmmss") + ".snap");
        snapshot.Save(path);
        foreach (var old in List(snapshot.Header.RootPath).Skip(keep))
            Delete(old);
        return path;
    }

    /// <summary>Guarda solo si algo cambió respecto a la última instantánea (para no llenarse de copias iguales).</summary>
    public string? SaveIfChanged(TreeSnapshot snapshot, int keep = 20)
    {
        var latest = List(snapshot.Header.RootPath).FirstOrDefault();
        if (latest?.FilePath is not null && latest.TotalSize == snapshot.Header.TotalSize
            && latest.FileCount == snapshot.Header.FileCount && latest.FolderCount == snapshot.Header.FolderCount)
        {
            try
            {
                var previous = TreeSnapshot.Load(latest.FilePath);
                if (previous.Header.IncludesFiles == snapshot.Header.IncludesFiles && SnapshotDiff.Compare(previous, snapshot).Count == 0)
                    return null;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or EndOfStreamException) { }
        }
        return Save(snapshot, keep);
    }

    public void Delete(SnapshotHeader header)
    {
        if (header.FilePath is null) return;
        try { File.Delete(header.FilePath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
