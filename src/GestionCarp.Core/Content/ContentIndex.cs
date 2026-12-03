using System.IO.Compression;
using System.Text;
using GestionCarp.Core.Search;

namespace GestionCarp.Core.Content;

/// <summary>
/// Índice de palabras del contenido de los documentos: para cada palabra, en qué documentos aparece.
/// Ocupa poco (solo palabras distintas, no el texto) y permite buscar «contenido:alquiler» al instante.
/// Se guarda en disco y solo se vuelven a leer los documentos nuevos o modificados.
/// </summary>
public sealed class ContentIndex : IContentLookup
{
    private const string Magic = "GCTEXT1";
    private const int MinWord = 2, MaxWord = 40;

    private sealed record Doc(string Path, string Key, long Size, DateTime Modified, int[] Words);

    private readonly object _lock = new();
    private readonly Dictionary<string, int> _vocabulary = new(StringComparer.Ordinal);
    private readonly List<string> _words = new();
    private readonly List<List<int>> _postings = new();
    private readonly List<Doc?> _docs = new();
    private readonly Dictionary<string, int> _byKey = new(StringComparer.Ordinal);

    public int Count { get { lock (_lock) return _byKey.Count; } }

    /// <summary>Documentos de los que se sacó algo de texto.</summary>
    public int WithText => Volatile.Read(ref _withText);
    private int _withText;

    private static string Key(string path) => SearchQuery.Normalize(path).Replace('/', '\\');

    /// <summary>Palabras distintas de un texto, normalizadas (minúsculas y sin tildes).</summary>
    public static HashSet<string> Words(string text)
    {
        var words = new HashSet<string>(StringComparer.Ordinal);
        string normalized = SearchQuery.Normalize(text);
        int start = -1;
        for (int i = 0; i <= normalized.Length; i++)
        {
            bool letter = i < normalized.Length && char.IsLetterOrDigit(normalized[i]);
            if (letter && start < 0) start = i;
            else if (!letter && start >= 0)
            {
                int length = i - start;
                if (length is >= MinWord and <= MaxWord) words.Add(normalized.Substring(start, length));
                start = -1;
            }
        }
        return words;
    }

    /// <summary>Documentos (rutas normalizadas) que contienen todas las palabras; cada una puede ser parte de una palabra.</summary>
    public IReadOnlySet<string> FindPaths(string normalizedText)
    {
        var terms = Words(normalizedText);
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (terms.Count == 0) return result;
        lock (_lock)
        {
            HashSet<int>? docs = null;
            foreach (var term in terms)
            {
                var matches = new HashSet<int>();
                for (int w = 0; w < _words.Count; w++)
                    if (_words[w].Contains(term, StringComparison.Ordinal))
                        foreach (int doc in _postings[w])
                            if (_docs[doc] is not null) matches.Add(doc);
                if (docs is null) docs = matches; else docs.IntersectWith(matches);
                if (docs.Count == 0) return result;
            }
            foreach (int doc in docs!) result.Add(_docs[doc]!.Key);
        }
        return result;
    }

    /// <summary>Pone el índice al día: lee los documentos nuevos o cambiados y olvida los que ya no están.</summary>
    public int Update(IReadOnlyList<(string Path, long Size, DateTime Modified)> files, IProgress<(int Done, int Total)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var current = new HashSet<string>(StringComparer.Ordinal);
        var pending = new List<(string Path, long Size, DateTime Modified, string Key)>();
        lock (_lock)
        {
            foreach (var (path, size, modified) in files)
            {
                string key = Key(path);
                if (!current.Add(key)) continue;
                if (_byKey.TryGetValue(key, out int id) && _docs[id] is { } d && d.Size == size && d.Modified == modified) continue;
                pending.Add((path, size, modified, key));
            }
            foreach (var key in _byKey.Keys.Where(k => !current.Contains(k)).ToList()) Remove(key);
        }

        int done = 0;
        Parallel.ForEach(pending, new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = cancellationToken }, file =>
        {
            var words = Words(TextExtractor.Extract(file.Path));
            lock (_lock) Add(file.Path, file.Key, file.Size, file.Modified, words);
            int n = Interlocked.Increment(ref done);
            if (n % 10 == 0 || n == pending.Count) progress?.Report((n, pending.Count));
        });
        lock (_lock) CompactIfNeeded();
        return pending.Count;
    }

    /// <summary>Olvida los documentos de los que no se sacó texto (para volver a leerlos, por ejemplo al activar el OCR).</summary>
    public int ForgetEmpty()
    {
        lock (_lock)
        {
            var empty = _byKey.Where(p => _docs[p.Value]!.Words.Length == 0).Select(p => p.Key).ToList();
            foreach (var key in empty) Remove(key);
            CompactIfNeeded();
            return empty.Count;
        }
    }

    /// <summary>
    /// Los documentos que se vuelven a leer o desaparecen dejan huecos (y palabras que ya nadie usa). Cuando los
    /// huecos son muchos, se rehace todo con lo vivo para que la memoria no crezca sin parar.
    /// </summary>
    private void CompactIfNeeded()
    {
        int dead = _docs.Count - _byKey.Count;
        if (dead < 500 || dead < _byKey.Count / 2) return;
        var live = _docs.Where(d => d is not null).Select(d => (Doc: d!, Words: d!.Words.Select(w => _words[w]).ToArray())).ToList();
        _vocabulary.Clear();
        _words.Clear();
        _postings.Clear();
        _docs.Clear();
        _byKey.Clear();
        _withText = 0;
        foreach (var (doc, words) in live) Add(doc.Path, doc.Key, doc.Size, doc.Modified, words);
        _vocabulary.TrimExcess();
        _byKey.TrimExcess();
    }

    /// <summary>Huecos que dejaron los documentos que se volvieron a leer o desaparecieron (para pruebas).</summary>
    internal int DeadDocuments { get { lock (_lock) return _docs.Count - _byKey.Count; } }

    private void Remove(string key)
    {
        if (!_byKey.Remove(key, out int id)) return;
        if (_docs[id]!.Words.Length > 0) _withText--;
        _docs[id] = null; // las listas de cada palabra se limpian al guardar y volver a cargar
    }

    private void Add(string path, string key, long size, DateTime modified, IEnumerable<string> words)
    {
        Remove(key);
        var ids = new List<int>();
        int docId = _docs.Count;
        foreach (var word in words)
        {
            if (!_vocabulary.TryGetValue(word, out int w))
            {
                w = _words.Count;
                _vocabulary[word] = w;
                _words.Add(word);
                _postings.Add(new List<int>());
            }
            _postings[w].Add(docId);
            ids.Add(w);
        }
        _docs.Add(new Doc(path, key, size, modified, ids.ToArray()));
        if (ids.Count > 0) _withText++;
        _byKey[key] = docId;
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + ".tmp";
        lock (_lock)
        {
            using var file = File.Create(temp);
            using var zip = new GZipStream(file, CompressionLevel.Fastest);
            using var w = new BinaryWriter(zip, Encoding.UTF8);
            var live = _docs.Where(d => d is not null).Select(d => d!).ToList();
            w.Write(Magic);
            w.Write(live.Count);
            foreach (var d in live)
            {
                w.Write(d.Path);
                w.Write(d.Size);
                w.Write(d.Modified.Ticks);
                w.Write(d.Words.Length);
                foreach (int word in d.Words) w.Write(_words[word]);
            }
        }
        File.Move(temp, path, overwrite: true);
    }

    public static ContentIndex Load(string path)
    {
        var index = new ContentIndex();
        if (!File.Exists(path)) return index;
        try
        {
            using var file = File.OpenRead(path);
            using var zip = new GZipStream(file, CompressionMode.Decompress);
            using var r = new BinaryReader(zip, Encoding.UTF8);
            if (r.ReadString() != Magic) return index;
            int count = r.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                string docPath = r.ReadString();
                long size = r.ReadInt64();
                var modified = new DateTime(r.ReadInt64());
                int n = r.ReadInt32();
                var words = new string[n];
                for (int k = 0; k < n; k++) words[k] = r.ReadString();
                index.Add(docPath, Key(docPath), size, modified, words);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or EndOfStreamException or UnauthorizedAccessException)
        {
            return new ContentIndex();
        }
        return index;
    }
}
