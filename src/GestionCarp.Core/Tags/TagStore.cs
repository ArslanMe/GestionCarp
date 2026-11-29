using System.Text.Json;
using GestionCarp.Core.Localization;
using GestionCarp.Core.Search;

namespace GestionCarp.Core.Tags;

/// <summary>Una etiqueta de color. El nombre se puede cambiar; el color (y su id) no.</summary>
public sealed class TagDefinition
{
    public string Id { get; set; } = "";

    /// <summary>Nombre puesto por el usuario. Null = el de serie en el idioma actual.</summary>
    public string? Name { get; set; }

    public string Color { get; set; } = "#94A3B8";

    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? L.T(Id switch
    {
        "red" => "tag_red",
        "orange" => "tag_orange",
        "yellow" => "tag_yellow",
        "green" => "tag_green",
        "blue" => "tag_blue",
        "purple" => "tag_purple",
        _ => "tag_gray",
    }) : Name!;
}

/// <summary>
/// Etiquetas de colores para archivos y carpetas (como en macOS): se guardan en un archivo de la app y siguen a
/// los archivos cuando GestionCarp los renombra o mueve. Se buscan con «tag:nombre».
/// </summary>
public sealed class TagStore : ITagLookup
{
    private sealed class Data
    {
        public List<TagDefinition> Tags { get; set; } = new();
        public Dictionary<string, List<string>> Items { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public static IReadOnlyList<(string Id, string Color, string[] ColorNames)> Colors { get; } = new[]
    {
        ("red", "#EF4444", new[] { "rojo", "red", "vermelho" }),
        ("orange", "#F97316", new[] { "naranja", "orange", "laranja" }),
        ("yellow", "#EAB308", new[] { "amarillo", "yellow", "amarelo" }),
        ("green", "#22C55E", new[] { "verde", "green" }),
        ("blue", "#3B82F6", new[] { "azul", "blue" }),
        ("purple", "#A855F7", new[] { "morado", "purple", "roxo" }),
        ("gray", "#94A3B8", new[] { "gris", "gray", "grey", "cinza" }),
    };

    private readonly object _lock = new();
    private readonly string? _filePath;
    private Data _data = new();

    public TagStore(string? filePath = null)
    {
        _filePath = filePath;
        if (filePath is not null && File.Exists(filePath))
        {
            try { _data = JsonSerializer.Deserialize<Data>(File.ReadAllText(filePath)) ?? new Data(); }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { _data = new Data(); }
            _data.Items = new Dictionary<string, List<string>>(_data.Items, StringComparer.OrdinalIgnoreCase);
        }
        foreach (var (id, color, _) in Colors)
            if (_data.Tags.All(t => t.Id != id)) _data.Tags.Add(new TagDefinition { Id = id, Color = color });
        _data.Tags = Colors.Select(c => _data.Tags.First(t => t.Id == c.Id)).ToList();
    }

    public event EventHandler? Changed;

    public IReadOnlyList<TagDefinition> Definitions => _data.Tags;

    public TagDefinition? Definition(string id) => _data.Tags.FirstOrDefault(t => t.Id == id);

    public int TaggedCount { get { lock (_lock) return _data.Items.Count; } }

    private static string Clean(string path) => Path.TrimEndingDirectorySeparator(path);

    /// <summary>Cuántos elementos tiene cada etiqueta.</summary>
    public Dictionary<string, int> CountByTag()
    {
        lock (_lock)
            return Colors.ToDictionary(c => c.Id, c => _data.Items.Values.Count(ids => ids.Contains(c.Id)));
    }

    /// <summary>Ids de las etiquetas de un elemento (en el orden de los colores).</summary>
    public IReadOnlyList<string> Get(string path)
    {
        lock (_lock)
            return _data.Items.TryGetValue(Clean(path), out var ids) ? Colors.Select(c => c.Id).Where(ids.Contains).ToList() : Array.Empty<string>();
    }

    public bool Has(string path, string id) => Get(path).Contains(id);

    /// <summary>Pone o quita una etiqueta a varios elementos (si todos la tienen, se quita; si no, se pone).</summary>
    public void Toggle(IReadOnlyCollection<string> paths, string id)
    {
        lock (_lock)
        {
            bool all = paths.All(p => _data.Items.TryGetValue(Clean(p), out var ids) && ids.Contains(id));
            foreach (var raw in paths)
            {
                string path = Clean(raw);
                if (!_data.Items.TryGetValue(path, out var ids)) _data.Items[path] = ids = new List<string>();
                if (all) ids.Remove(id);
                else if (!ids.Contains(id)) ids.Add(id);
                if (ids.Count == 0) _data.Items.Remove(path);
            }
        }
        SaveAndNotify();
    }

    public void Clear(IEnumerable<string> paths)
    {
        lock (_lock) foreach (var p in paths) _data.Items.Remove(Clean(p));
        SaveAndNotify();
    }

    public void Rename(string id, string? name)
    {
        if (Definition(id) is not { } tag) return;
        tag.Name = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        SaveAndNotify();
    }

    /// <summary>Un archivo o carpeta cambió de sitio o de nombre: sus etiquetas (y las de lo que contiene) lo siguen.</summary>
    public void Move(string from, string to)
    {
        from = Clean(from);
        to = Clean(to);
        bool changed = false;
        lock (_lock)
        {
            foreach (var key in _data.Items.Keys.ToList())
            {
                string? target = null;
                if (key.Equals(from, StringComparison.OrdinalIgnoreCase)) target = to;
                else if (key.StartsWith(from + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) target = to + key[from.Length..];
                if (target is null) continue;
                var ids = _data.Items[key];
                _data.Items.Remove(key);
                _data.Items[target] = ids;
                changed = true;
            }
        }
        if (changed) SaveAndNotify();
    }

    /// <summary>Olvida las etiquetas de lo que ya no existe (se llama de vez en cuando).</summary>
    public int Prune(Func<string, bool> exists)
    {
        int removed;
        lock (_lock)
        {
            var gone = _data.Items.Keys.Where(k => !exists(k)).ToList();
            foreach (var k in gone) _data.Items.Remove(k);
            removed = gone.Count;
        }
        if (removed > 0) SaveAndNotify();
        return removed;
    }

    /// <summary>Etiquetas cuyo nombre (actual o de serie) o color contiene el texto. "" = todas.</summary>
    public IReadOnlyList<string> MatchingIds(string normalizedText)
    {
        if (normalizedText.Length == 0) return Colors.Select(c => c.Id).ToList();
        return Colors.Where(c =>
        {
            var tag = Definition(c.Id)!;
            return SearchQuery.Normalize(tag.DisplayName).Contains(normalizedText, StringComparison.Ordinal)
                   || c.ColorNames.Any(n => n.StartsWith(normalizedText, StringComparison.Ordinal))
                   || c.Id.StartsWith(normalizedText, StringComparison.Ordinal);
        }).Select(c => c.Id).ToList();
    }

    public IReadOnlySet<string> FindPaths(string normalizedText)
    {
        var ids = MatchingIds(normalizedText);
        var result = new HashSet<string>(StringComparer.Ordinal);
        lock (_lock)
            foreach (var (path, tags) in _data.Items)
                if (tags.Any(ids.Contains)) result.Add(SearchQuery.Normalize(path).Replace('/', '\\'));
        return result;
    }

    private void SaveAndNotify()
    {
        if (_filePath is not null)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
                string json;
                lock (_lock) json = JsonSerializer.Serialize(_data, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(_filePath, json);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
