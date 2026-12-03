using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text;

namespace GestionCarp.Core.Common;

/// <summary>
/// Huellas ya calculadas, guardadas en disco: si un archivo tiene la misma ruta, tamaño y fecha que la última
/// vez, no hace falta volver a leerlo. Repetir la búsqueda de duplicados en la misma carpeta es casi instantáneo.
/// </summary>
public sealed class HashCache
{
    private const string Magic = "GCHH1";
    private static readonly TimeSpan Forget = TimeSpan.FromDays(120);

    private sealed record Entry(long Size, long Modified, string Hash, long LastUsed);

    private readonly ConcurrentDictionary<(string Path, bool Full), Entry> _items = new();
    private int _hits, _computed;

    public int Count => _items.Count;

    /// <summary>Huellas que se sacaron de la caché (sin leer el archivo).</summary>
    public int Hits => Volatile.Read(ref _hits);

    /// <summary>Huellas que hubo que calcular leyendo el archivo.</summary>
    public int Computed => Volatile.Read(ref _computed);

    /// <param name="full">Huella del archivo entero (o solo de su comienzo).</param>
    public string GetOrCompute(string path, long size, DateTime modified, bool full, Func<string> compute)
    {
        var key = (path, full);
        long now = DateTime.UtcNow.Ticks;
        if (_items.TryGetValue(key, out var entry) && entry.Size == size && entry.Modified == modified.Ticks)
        {
            _items[key] = entry with { LastUsed = now };
            Interlocked.Increment(ref _hits);
            return entry.Hash;
        }
        string hash = compute();
        _items[key] = new Entry(size, modified.Ticks, hash, now);
        Interlocked.Increment(ref _computed);
        return hash;
    }

    public static HashCache Load(string path)
    {
        var cache = new HashCache();
        if (!File.Exists(path)) return cache;
        try
        {
            using var file = File.OpenRead(path);
            using var zip = new GZipStream(file, CompressionMode.Decompress);
            using var r = new BinaryReader(zip, Encoding.UTF8);
            if (r.ReadString() != Magic) return cache;
            int count = r.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                string filePath = r.ReadString();
                bool full = r.ReadBoolean();
                cache._items[(filePath, full)] = new Entry(r.ReadInt64(), r.ReadInt64(), r.ReadString(), r.ReadInt64());
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or EndOfStreamException or UnauthorizedAccessException)
        {
            return new HashCache();
        }
        return cache;
    }

    /// <summary>Guarda las más usadas (como mucho <paramref name="maxEntries"/>) y olvida las que llevan meses sin usarse.</summary>
    public void Save(string path, int maxEntries = 300_000)
    {
        long oldest = (DateTime.UtcNow - Forget).Ticks;
        var keep = _items.Where(p => p.Value.LastUsed >= oldest)
            .OrderByDescending(p => p.Value.LastUsed)
            .Take(maxEntries)
            .ToList();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + ".tmp";
        using (var file = File.Create(temp))
        using (var zip = new GZipStream(file, CompressionLevel.Fastest))
        using (var w = new BinaryWriter(zip, Encoding.UTF8))
        {
            w.Write(Magic);
            w.Write(keep.Count);
            foreach (var ((filePath, full), e) in keep)
            {
                w.Write(filePath);
                w.Write(full);
                w.Write(e.Size);
                w.Write(e.Modified);
                w.Write(e.Hash);
                w.Write(e.LastUsed);
            }
        }
        File.Move(temp, path, overwrite: true);
    }
}
