using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text;
using GestionCarp.Core.Metadata;

namespace GestionCarp.Core.Search;

/// <summary>Un documento con su título y autor.</summary>
public sealed record DocumentInfo(string Path, long Size, DateTime Modified, string Title, string Author);

/// <summary>
/// Catálogo con el título y el autor de los documentos indexados (PDF, Word, Excel, PowerPoint, LibreOffice, EPUB),
/// para buscar «dentro» de ellos sin abrirlos cada vez. Se guarda en disco y solo se vuelven a leer los
/// documentos nuevos o modificados.
/// </summary>
public sealed class DocumentCatalog : IDocumentLookup
{
    public static readonly IReadOnlySet<string> Extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".docx", ".docm", ".xlsx", ".xlsm", ".pptx", ".pptm", ".odt", ".ods", ".odp", ".epub",
    };

    private const string Magic = "GCDOCS1";
    private readonly ConcurrentDictionary<string, (DocumentInfo Info, string Title, string Author)> _byPath = new(StringComparer.Ordinal);

    public int Count => _byPath.Count;

    /// <summary>Cuántos tienen título o autor (los demás no se pueden encontrar por contenido).</summary>
    public int WithMetadata => _byPath.Values.Count(v => v.Info.Title.Length > 0 || v.Info.Author.Length > 0);

    /// <summary>La misma forma que usa el índice: minúsculas, sin tildes y con «\».</summary>
    private static string Key(string path) => SearchQuery.Normalize(path).Replace('/', '\\');

    public static bool IsDocument(string path) => Extensions.Contains(Path.GetExtension(path));

    public (string Title, string Author)? Find(string normalizedPath)
        => _byPath.TryGetValue(normalizedPath, out var entry) && (entry.Title.Length > 0 || entry.Author.Length > 0)
            ? (entry.Title, entry.Author) : null;

    /// <summary>Título y autor tal cual (para mostrarlos en los resultados).</summary>
    public DocumentInfo? Get(string fullPath)
        => _byPath.TryGetValue(Key(fullPath), out var entry) ? entry.Info : null;

    /// <summary>
    /// Pone el catálogo al día con la lista actual de documentos: lee los nuevos o cambiados y olvida los que
    /// ya no están. Devuelve cuántos se leyeron.
    /// </summary>
    public int Update(IReadOnlyList<(string Path, long Size, DateTime Modified)> documents, IProgress<(int Done, int Total)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var current = new HashSet<string>(StringComparer.Ordinal);
        var pending = new List<(string Path, long Size, DateTime Modified, string Key)>();
        foreach (var (path, size, modified) in documents)
        {
            string key = Key(path);
            current.Add(key);
            if (_byPath.TryGetValue(key, out var known) && known.Info.Size == size && known.Info.Modified == modified) continue;
            pending.Add((path, size, modified, key));
        }
        foreach (var key in _byPath.Keys.Where(k => !current.Contains(k)).ToList()) _byPath.TryRemove(key, out _);

        int done = 0;
        Parallel.ForEach(pending, new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = cancellationToken }, doc =>
        {
            var meta = MetadataReader.Read(doc.Path);
            Add(new DocumentInfo(doc.Path, doc.Size, doc.Modified, (meta.Title ?? "").Trim(), (meta.Author ?? "").Trim()), doc.Key);
            int n = Interlocked.Increment(ref done);
            if (n % 25 == 0 || n == pending.Count) progress?.Report((n, pending.Count));
        });
        return pending.Count;
    }

    private void Add(DocumentInfo info, string? key = null)
        => _byPath[key ?? Key(info.Path)] = (info, SearchQuery.Normalize(info.Title), SearchQuery.Normalize(info.Author));

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + ".tmp";
        using (var file = File.Create(temp))
        using (var zip = new GZipStream(file, CompressionLevel.Fastest))
        using (var w = new BinaryWriter(zip, Encoding.UTF8))
        {
            var entries = _byPath.Values.Select(v => v.Info).ToList();
            w.Write(Magic);
            w.Write(entries.Count);
            foreach (var e in entries)
            {
                w.Write(e.Path);
                w.Write(e.Size);
                w.Write(e.Modified.Ticks);
                w.Write(e.Title);
                w.Write(e.Author);
            }
        }
        File.Move(temp, path, overwrite: true);
    }

    public static DocumentCatalog Load(string path)
    {
        var catalog = new DocumentCatalog();
        if (!File.Exists(path)) return catalog;
        try
        {
            using var file = File.OpenRead(path);
            using var zip = new GZipStream(file, CompressionMode.Decompress);
            using var r = new BinaryReader(zip, Encoding.UTF8);
            if (r.ReadString() != Magic) return catalog;
            int count = r.ReadInt32();
            for (int i = 0; i < count; i++)
                catalog.Add(new DocumentInfo(r.ReadString(), r.ReadInt64(), new DateTime(r.ReadInt64()), r.ReadString(), r.ReadString()));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or EndOfStreamException or UnauthorizedAccessException)
        {
            return new DocumentCatalog();
        }
        return catalog;
    }
}
