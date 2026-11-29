namespace GestionCarp.Core.Search;

/// <summary>
/// Varios índices (uno por unidad o carpeta) vistos como uno solo. Es inmutable: si se conecta o se
/// desconecta una unidad se crea un conjunto nuevo, así los resultados ya mostrados siguen siendo válidos.
/// Los ids combinan la parte (6 bits) y el id dentro de ella (25 bits).
/// </summary>
public sealed class IndexSet
{
    private const int PartBits = 25;
    private const int LocalMask = (1 << PartBits) - 1;
    public const int MaxParts = 63;

    private readonly IReadOnlyList<FileIndex> _parts;

    public IndexSet(IEnumerable<FileIndex> parts)
    {
        _parts = parts.Take(MaxParts).ToList();
    }

    public IReadOnlyList<FileIndex> Parts => _parts;
    public int Count => _parts.Sum(p => p.Count);
    public IReadOnlyList<string> Roots => _parts.SelectMany(p => p.Roots).ToList();

    private static int Encode(int part, int local) => (part << PartBits) | local;
    private static (int Part, int Local) Decode(int id) => (id >> PartBits, id & LocalMask);

    public IndexEntry Get(int id)
    {
        var (part, local) = Decode(id);
        return _parts[part].Get(local) with { Id = id };
    }

    /// <summary>Busca en todas las partes y mezcla los resultados ordenados por nombre.</summary>
    public int[] Search(SearchQuery query, CancellationToken cancellationToken = default)
    {
        var results = new int[_parts.Count][];
        Parallel.For(0, _parts.Count, new ParallelOptions { CancellationToken = cancellationToken },
            i => results[i] = _parts[i].Search(query, cancellationToken));
        return Merge(results);
    }

    /// <summary>Búsqueda incremental dentro de unos resultados anteriores de este mismo conjunto.</summary>
    public int[] SearchWithin(IReadOnlyList<int> previous, SearchQuery query, CancellationToken cancellationToken = default)
    {
        var byPart = new List<int>[_parts.Count];
        for (int i = 0; i < byPart.Length; i++) byPart[i] = new List<int>();
        foreach (int id in previous)
        {
            var (part, local) = Decode(id);
            if (part < byPart.Length) byPart[part].Add(local);
        }
        var results = new int[_parts.Count][];
        for (int i = 0; i < _parts.Count; i++)
            results[i] = byPart[i].Count == 0 ? Array.Empty<int>() : _parts[i].SearchWithin(byPart[i], query, cancellationToken);
        return Merge(results);
    }

    /// <summary>Une las listas (cada una ya ordenada por nombre) en una sola lista ordenada.</summary>
    private int[] Merge(int[][] perPart)
    {
        int total = perPart.Sum(r => r.Length);
        var merged = new int[total];
        var queue = new PriorityQueue<(int Part, int Position), (string Name, int Part, int Local)>(
            Comparer<(string Name, int Part, int Local)>.Create((a, b) =>
            {
                int c = string.CompareOrdinal(a.Name, b.Name);
                if (c != 0) return c;
                c = a.Part.CompareTo(b.Part);
                return c != 0 ? c : a.Local.CompareTo(b.Local);
            }));

        for (int p = 0; p < perPart.Length; p++)
            if (perPart[p].Length > 0)
                queue.Enqueue((p, 0), (_parts[p].NormalizedNameOf(perPart[p][0]), p, perPart[p][0]));

        if (queue.Count <= 1)
        {
            // Una sola parte con resultados: no hace falta mezclar.
            for (int p = 0; p < perPart.Length; p++)
                if (perPart[p].Length > 0)
                    for (int i = 0; i < perPart[p].Length; i++) merged[i] = Encode(p, perPart[p][i]);
            return merged;
        }

        int k = 0;
        while (queue.TryDequeue(out var item, out _))
        {
            int local = perPart[item.Part][item.Position];
            merged[k++] = Encode(item.Part, local);
            int next = item.Position + 1;
            if (next < perPart[item.Part].Length)
                queue.Enqueue((item.Part, next), (_parts[item.Part].NormalizedNameOf(perPart[item.Part][next]), item.Part, perPart[item.Part][next]));
        }
        return merged;
    }

    public int[] Sort(int[] ids, SearchSort sort, bool descending)
    {
        var copy = (int[])ids.Clone();
        if (sort == SearchSort.Name)
        {
            var names = copy.Select(id => { var (p, l) = Decode(id); return _parts[p].NormalizedNameOf(l); }).ToArray();
            Array.Sort(names, copy, StringComparer.Ordinal);
        }
        else if (sort == SearchSort.Path)
        {
            var keys = copy.Select(id =>
            {
                var (p, l) = Decode(id);
                return _parts[p].NormalizedFolderOf(l) + "\\" + _parts[p].NormalizedNameOf(l);
            }).ToArray();
            Array.Sort(keys, copy, StringComparer.Ordinal);
        }
        else
        {
            var keys = copy.Select(id =>
            {
                var (p, l) = Decode(id);
                return sort == SearchSort.Size ? _parts[p].SizeOf(l) : _parts[p].ModifiedOf(l);
            }).ToArray();
            Array.Sort(keys, copy);
        }
        if (descending) Array.Reverse(copy);
        return copy;
    }
}
