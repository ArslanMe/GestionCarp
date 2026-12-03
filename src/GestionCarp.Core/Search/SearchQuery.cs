using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace GestionCarp.Core.Search;

/// <summary>Datos de un elemento que necesita la búsqueda para decidir si coincide.</summary>
public interface ISearchCandidate
{
    /// <summary>Nombre normalizado (minúsculas, sin acentos si se ignoran).</summary>
    string NormalizedName { get; }
    string Name { get; }
    bool IsDirectory { get; }
    long Size { get; }
    DateTime Modified { get; }

    /// <summary>Ruta completa normalizada (solo se calcula si la búsqueda la necesita).</summary>
    string NormalizedPath { get; }
}

/// <summary>Título y autor de los documentos (PDF, Word, EPUB…), ya normalizados, para «doc:», «titulo:» y «autor:».</summary>
public interface IDocumentLookup
{
    /// <summary>Busca por la ruta completa normalizada (como <see cref="ISearchCandidate.NormalizedPath"/>).</summary>
    (string Title, string Author)? Find(string normalizedPath);
}

/// <summary>Documentos que contienen unas palabras («contenido:alquiler»).</summary>
public interface IContentLookup
{
    /// <summary>Rutas completas normalizadas de los documentos que contienen todas las palabras.</summary>
    IReadOnlySet<string> FindPaths(string normalizedText);
}

/// <summary>Elementos con etiquetas de color («tag:importante»).</summary>
public interface ITagLookup
{
    /// <summary>Rutas normalizadas con una etiqueta cuyo nombre o color contiene el texto ("" = cualquier etiqueta).</summary>
    IReadOnlySet<string> FindPaths(string normalizedText);
}

/// <summary>Fuentes de datos extra para las funciones de búsqueda que no dependen del nombre.</summary>
public sealed class SearchProviders
{
    public IDocumentLookup? Documents { get; init; }
    public IContentLookup? Content { get; init; }
    public ITagLookup? Tags { get; init; }
}

/// <summary>
/// Búsqueda con la sintaxis de Everything (voidtools):
/// espacio = Y, | = O, ! = NO, "frase exacta", comodines * y ?, \ para buscar en la ruta,
/// ext:mkv;mp4, size:&gt;1gb, size:10mb..50mb, dm:today / dm:7days / dm:2024, folder:, file: y unidades (c:).
/// </summary>
public sealed class SearchQuery
{
    private readonly List<List<Term>> _groups; // Y entre grupos, O dentro de cada grupo

    private SearchQuery(List<List<Term>> groups, bool ignoreAccents, bool matchPath)
    {
        _groups = groups;
        IgnoreAccents = ignoreAccents;
        MatchPath = matchPath;
        NeedsPath = groups.SelectMany(g => g).Any(t => t.UsesPath);
    }

    public bool IgnoreAccents { get; }
    public bool MatchPath { get; }

    /// <summary>Alguna condición mira la ruta completa (más lento que solo el nombre).</summary>
    public bool NeedsPath { get; }

    /// <summary>Consulta vacía: todo coincide.</summary>
    public bool IsEmpty => _groups.Count == 0;

    /// <summary>
    /// ¿Los resultados de <paramref name="next"/> son un subconjunto de los de <paramref name="previous"/>?
    /// Ocurre al seguir escribiendo una búsqueda de solo palabras (sin !, |, comodines, comillas ni funciones):
    /// entonces basta con buscar dentro de los resultados anteriores.
    /// </summary>
    public static bool IsRefinement(string previous, string next)
    {
        if (previous.Trim().Length == 0 || !next.StartsWith(previous, StringComparison.Ordinal)) return false;
        return previous.IndexOfAny(new[] { '!', '|', '*', '?', '"', ':' }) < 0
               && next.IndexOfAny(new[] { '!', '|', '"' }) < 0;
    }

    /// <param name="documents">Para buscar por título o autor de documentos («doc:contrato», «autor:pérez»).</param>
    public static SearchQuery Parse(string text, bool ignoreAccents = true, bool matchPath = false, IDocumentLookup? documents = null,
        SearchProviders? providers = null)
    {
        providers ??= new SearchProviders { Documents = documents };
        if (providers.Documents is null && documents is not null) providers = new SearchProviders { Documents = documents, Content = providers.Content, Tags = providers.Tags };
        var groups = new List<List<Term>>();
        foreach (var token in Tokenize(text ?? ""))
        {
            var alternatives = SplitAlternatives(token)
                .Select(a => Term.Parse(a, ignoreAccents, matchPath, providers))
                .Where(t => t is not null)
                .Select(t => t!)
                .ToList();
            if (alternatives.Count > 0) groups.Add(alternatives);
        }
        return new SearchQuery(groups, ignoreAccents, matchPath);
    }

    public bool IsMatch(ISearchCandidate item)
    {
        foreach (var group in _groups)
        {
            bool any = false;
            foreach (var term in group)
            {
                if (term.IsMatch(item)) { any = true; break; }
            }
            if (!any) return false;
        }
        return true;
    }

    /// <summary>Atajo para filtrar listas por nombre (Explorador, Renombrador).</summary>
    public bool IsMatch(string name, bool isDirectory = false, long size = 0, DateTime? modified = null, string? fullPath = null)
        => IsMatch(new SimpleCandidate(name, isDirectory, size, modified ?? DateTime.MinValue, fullPath ?? name, IgnoreAccents));

    /// <summary>
    /// Tramos (inicio, longitud) del nombre que coinciden con las palabras buscadas, para resaltarlos
    /// en negrita como hace Everything. Solo palabras normales y la parte fija de los comodines.
    /// </summary>
    public IReadOnlyList<(int Start, int Length)> Highlights(string name)
    {
        string normalized = Normalize(name, IgnoreAccents);
        if (normalized.Length != name.Length) return Array.Empty<(int, int)>(); // no se puede alinear con el original
        var marks = new bool[name.Length];
        foreach (var term in _groups.SelectMany(g => g))
        {
            foreach (var literal in term.HighlightTexts())
            {
                if (literal.Length == 0) continue;
                int at = 0;
                while ((at = normalized.IndexOf(literal, at, StringComparison.Ordinal)) >= 0)
                {
                    for (int i = at; i < at + literal.Length; i++) marks[i] = true;
                    at += literal.Length;
                }
            }
        }
        var ranges = new List<(int, int)>();
        for (int i = 0; i < marks.Length; i++)
        {
            if (!marks[i]) continue;
            int start = i;
            while (i < marks.Length && marks[i]) i++;
            ranges.Add((start, i - start));
        }
        return ranges;
    }

    /// <summary>Minúsculas y, opcionalmente, sin tildes («Canción» → «cancion»).</summary>
    public static string Normalize(string text, bool ignoreAccents = true)
    {
        string lower = text.ToLowerInvariant();
        if (!ignoreAccents) return lower;
        bool ascii = true;
        foreach (char c in lower) { if (c > 127) { ascii = false; break; } }
        if (ascii) return lower;

        var decomposed = lower.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (char c in decomposed)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    // ---------------------------------------------------------------------

    /// <summary>Separa por espacios, respetando el texto entre comillas.</summary>
    private static IEnumerable<string> Tokenize(string text)
    {
        var sb = new StringBuilder();
        bool quoted = false;
        foreach (char c in text)
        {
            if (c == '"') { quoted = !quoted; sb.Append(c); continue; }
            if (char.IsWhiteSpace(c) && !quoted)
            {
                if (sb.Length > 0) { yield return sb.ToString(); sb.Clear(); }
                continue;
            }
            sb.Append(c);
        }
        if (sb.Length > 0) yield return sb.ToString();
    }

    private static IEnumerable<string> SplitAlternatives(string token)
    {
        var sb = new StringBuilder();
        bool quoted = false;
        foreach (char c in token)
        {
            if (c == '"') quoted = !quoted;
            if (c == '|' && !quoted)
            {
                if (sb.Length > 0) yield return sb.ToString();
                sb.Clear();
                continue;
            }
            sb.Append(c);
        }
        if (sb.Length > 0) yield return sb.ToString();
    }

    private sealed record SimpleCandidate(string Name, bool IsDirectory, long Size, DateTime Modified, string Path, bool IgnoreAccents) : ISearchCandidate
    {
        public string NormalizedName => Normalize(Name, IgnoreAccents);
        public string NormalizedPath => Normalize(Path, IgnoreAccents);
    }

    // =====================================================================

    private abstract class Term
    {
        public bool Negated { get; init; }
        public virtual bool UsesPath => false;

        public bool IsMatch(ISearchCandidate item) => Matches(item) != Negated;

        /// <summary>Textos a resaltar en el nombre (ninguno si es una negación o no mira el nombre).</summary>
        public IEnumerable<string> HighlightTexts() => Negated ? Array.Empty<string>() : Literals();

        protected virtual IEnumerable<string> Literals() => Array.Empty<string>();

        protected abstract bool Matches(ISearchCandidate item);

        public static Term? Parse(string raw, bool ignoreAccents, bool matchPath, SearchProviders? providers = null)
        {
            var documents = providers?.Documents;
            bool negated = false;
            while (raw.StartsWith('!')) { negated = !negated; raw = raw[1..]; }
            if (raw.Length == 0) return null;

            int colon = raw.IndexOf(':');
            if (colon > 1 && !raw.StartsWith('"'))
            {
                string function = raw[..colon].ToLowerInvariant();
                string value = raw[(colon + 1)..].Trim('"');
                Term? special = function switch
                {
                    "ext" => new ExtensionTerm(value) { Negated = negated },
                    "size" => SizeTerm.TryCreate(value, negated),
                    "dm" or "datemodified" or "date-modified" => DateTerm.TryCreate(value, negated),
                    "folder" or "carpeta" or "pasta" => new KindTerm(true) { Negated = negated },
                    "file" or "archivo" or "arquivo" => new KindTerm(false) { Negated = negated },
                    "path" or "ruta" or "caminho" => TextTerm.Create(value, ignoreAccents, inPath: true, negated),
                    "doc" or "documento" => DocumentTerm.Create(value, DocumentField.Any, ignoreAccents, documents, negated),
                    "titulo" or "título" or "title" => DocumentTerm.Create(value, DocumentField.Title, ignoreAccents, documents, negated),
                    "autor" or "author" => DocumentTerm.Create(value, DocumentField.Author, ignoreAccents, documents, negated),
                    "contenido" or "content" or "conteudo" or "texto" or "text" => value.Length == 0 ? null
                        : new SetTerm(() => providers?.Content?.FindPaths(Normalize(value, ignoreAccents)), filesOnly: true) { Negated = negated },
                    "tag" or "etiqueta" => new SetTerm(() => providers?.Tags?.FindPaths(Normalize(value, ignoreAccents)), filesOnly: false) { Negated = negated },
                    _ => null,
                };
                if (special is not null) return special;
            }

            // Unidad: «c:» → todo lo que está en C:\
            if (raw.Length == 2 && raw[1] == ':' && char.IsLetter(raw[0]))
                return new DriveTerm(char.ToLowerInvariant(raw[0])) { Negated = negated };

            bool quoted = raw.Length >= 2 && raw.StartsWith('"') && raw.EndsWith('"');
            string text = raw.Replace("\"", "");
            if (text.Length == 0) return null;
            bool inPath = matchPath || text.Contains('\\') || text.Contains('/');
            if (!quoted && (text.Contains('*') || text.Contains('?')))
                return new WildcardTerm(text, ignoreAccents, inPath) { Negated = negated };
            return TextTerm.Create(text, ignoreAccents, inPath, negated);
        }
    }

    /// <summary>
    /// Coincide si la ruta está en un conjunto que se calcula una sola vez por búsqueda
    /// («contenido:» con el índice de palabras, «tag:» con las etiquetas).
    /// </summary>
    private sealed class SetTerm : Term
    {
        private readonly Lazy<IReadOnlySet<string>?> _set;
        private readonly Lazy<HashSet<string>> _names;
        private readonly bool _filesOnly;

        public SetTerm(Func<IReadOnlySet<string>?> compute, bool filesOnly)
        {
            _set = new Lazy<IReadOnlySet<string>?>(compute, LazyThreadSafetyMode.ExecutionAndPublication);
            // Los nombres sueltos sirven de filtro rápido: así solo se arma la ruta completa de los que pueden coincidir.
            _names = new Lazy<HashSet<string>>(() => (_set.Value ?? new HashSet<string>())
                .Select(path => path[(path.LastIndexOf('\\') + 1)..]).ToHashSet(StringComparer.Ordinal),
                LazyThreadSafetyMode.ExecutionAndPublication);
            _filesOnly = filesOnly;
        }

        public override bool UsesPath => true;

        protected override bool Matches(ISearchCandidate item)
            => !(_filesOnly && item.IsDirectory) && _set.Value is { Count: > 0 } set
               && _names.Value.Contains(item.NormalizedName) && set.Contains(item.NormalizedPath);
    }

    private enum DocumentField { Any, Title, Author }

    /// <summary>«doc:contrato» (título o autor), «titulo:informe», «autor:pérez»: busca dentro de los documentos.</summary>
    private sealed class DocumentTerm : Term
    {
        private readonly string _text;
        private readonly DocumentField _field;
        private readonly IDocumentLookup? _documents;

        private DocumentTerm(string text, DocumentField field, IDocumentLookup? documents)
        {
            _text = text;
            _field = field;
            _documents = documents;
        }

        public override bool UsesPath => true;

        public static Term? Create(string value, DocumentField field, bool ignoreAccents, IDocumentLookup? documents, bool negated)
            => value.Length == 0 ? null : new DocumentTerm(Normalize(value, ignoreAccents), field, documents) { Negated = negated };

        protected override bool Matches(ISearchCandidate item)
        {
            if (item.IsDirectory || _documents?.Find(item.NormalizedPath) is not { } doc) return false;
            return _field switch
            {
                DocumentField.Title => doc.Title.Contains(_text, StringComparison.Ordinal),
                DocumentField.Author => doc.Author.Contains(_text, StringComparison.Ordinal),
                _ => doc.Title.Contains(_text, StringComparison.Ordinal) || doc.Author.Contains(_text, StringComparison.Ordinal),
            };
        }
    }

    private sealed class TextTerm : Term
    {
        private readonly string _text;
        private readonly bool _inPath;

        private TextTerm(string text, bool inPath) { _text = text; _inPath = inPath; }

        public override bool UsesPath => _inPath;

        public static TextTerm Create(string text, bool ignoreAccents, bool inPath, bool negated)
            => new(Normalize(text.Replace('/', '\\'), ignoreAccents), inPath) { Negated = negated };

        protected override bool Matches(ISearchCandidate item)
            => (_inPath ? item.NormalizedPath : item.NormalizedName).Contains(_text, StringComparison.Ordinal);

        protected override IEnumerable<string> Literals()
        {
            // En una búsqueda de ruta («\series\lost») se resalta el último trozo si cae en el nombre.
            string last = _text.Split('\\', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "";
            return new[] { _inPath ? last : _text };
        }
    }

    private sealed class WildcardTerm : Term
    {
        private readonly Regex _regex;
        private readonly bool _inPath;
        private readonly string? _suffix; // «*.mkv»: basta comprobar el final (mucho más rápido)
        private readonly string? _prefix; // «cap*»: basta comprobar el principio

        public WildcardTerm(string pattern, bool ignoreAccents, bool inPath)
        {
            _inPath = inPath;
            string normalized = Normalize(pattern.Replace('/', '\\'), ignoreAccents);
            string inner = normalized.Length > 1 ? normalized[1..] : "";
            if (!inPath && normalized.StartsWith('*') && inner.IndexOfAny(new[] { '*', '?' }) < 0) _suffix = inner;
            string head = normalized.Length > 1 ? normalized[..^1] : "";
            if (!inPath && normalized.EndsWith('*') && head.IndexOfAny(new[] { '*', '?' }) < 0) _prefix = head;
            string lastSegment = normalized.Split('\\').Last();
            _literals = lastSegment.Split(new[] { '*', '?' }, StringSplitOptions.RemoveEmptyEntries);
            string regex = Regex.Escape(normalized).Replace(@"\*", ".*").Replace(@"\?", ".");
            // Como en Everything: con comodines el patrón debe coincidir con el nombre completo
            // (o con el final de la ruta si incluye «\»).
            _regex = new Regex((inPath ? "" : "^") + regex + "$", RegexOptions.CultureInvariant | RegexOptions.Singleline);
        }

        public override bool UsesPath => _inPath;

        protected override IEnumerable<string> Literals() => _literals;

        private string[] _literals = Array.Empty<string>();

        protected override bool Matches(ISearchCandidate item)
        {
            if (_suffix is not null) return item.NormalizedName.EndsWith(_suffix, StringComparison.Ordinal);
            if (_prefix is not null) return item.NormalizedName.StartsWith(_prefix, StringComparison.Ordinal);
            return _regex.IsMatch(_inPath ? item.NormalizedPath : item.NormalizedName);
        }
    }

    private sealed class ExtensionTerm : Term
    {
        private readonly HashSet<string> _extensions;

        public ExtensionTerm(string list)
            => _extensions = list.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(e => e.TrimStart('*', '.').ToLowerInvariant()).ToHashSet();

        protected override bool Matches(ISearchCandidate item)
        {
            if (item.IsDirectory) return false;
            int dot = item.Name.LastIndexOf('.');
            return dot > 0 && _extensions.Contains(item.Name[(dot + 1)..].ToLowerInvariant());
        }
    }

    private sealed class KindTerm : Term
    {
        private readonly bool _folders;
        public KindTerm(bool folders) => _folders = folders;
        protected override bool Matches(ISearchCandidate item) => item.IsDirectory == _folders;
    }

    private sealed class DriveTerm : Term
    {
        private readonly string _prefix;
        public DriveTerm(char drive) => _prefix = drive + ":\\";
        public override bool UsesPath => true;
        protected override bool Matches(ISearchCandidate item) => item.NormalizedPath.StartsWith(_prefix, StringComparison.Ordinal);
    }

    private sealed class SizeTerm : Term
    {
        private readonly long _min;
        private readonly long _max;

        private SizeTerm(long min, long max) { _min = min; _max = max; }

        public static SizeTerm? TryCreate(string value, bool negated)
        {
            value = value.Trim().ToLowerInvariant();
            if (value == "empty") return new SizeTerm(0, 0) { Negated = negated };
            int range = value.IndexOf("..", StringComparison.Ordinal);
            if (range >= 0)
                return ParseSize(value[..range], out long a) && ParseSize(value[(range + 2)..], out long b)
                    ? new SizeTerm(a, b) { Negated = negated } : null;

            string op = value.StartsWith(">=") || value.StartsWith("<=") ? value[..2]
                : value.StartsWith('>') || value.StartsWith('<') || value.StartsWith('=') ? value[..1] : "=";
            if (!ParseSize(value[(op == "=" && !value.StartsWith('=') ? 0 : op.Length)..], out long n)) return null;
            var (min, max) = op switch
            {
                ">" => (n + 1, long.MaxValue),
                ">=" => (n, long.MaxValue),
                "<" => (0L, n - 1),
                "<=" => (0L, n),
                _ => (n, n),
            };
            return new SizeTerm(min, max) { Negated = negated };
        }

        private static bool ParseSize(string text, out long bytes)
        {
            text = text.Trim();
            long unit = 1;
            foreach (var (suffix, factor) in new[] { ("tb", 1L << 40), ("gb", 1L << 30), ("mb", 1L << 20), ("kb", 1L << 10), ("b", 1L) })
            {
                if (text.EndsWith(suffix, StringComparison.Ordinal))
                {
                    unit = factor;
                    text = text[..^suffix.Length];
                    break;
                }
            }
            bool ok = double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double number);
            bytes = ok ? (long)(number * unit) : 0;
            return ok && number >= 0;
        }

        protected override bool Matches(ISearchCandidate item) => !item.IsDirectory && item.Size >= _min && item.Size <= _max;
    }

    private sealed class DateTerm : Term
    {
        private readonly DateTime _from;
        private readonly DateTime _to;

        private DateTerm(DateTime from, DateTime to) { _from = from; _to = to; }

        public static DateTerm? TryCreate(string value, bool negated)
        {
            value = value.Trim().ToLowerInvariant();
            var today = DateTime.Today;
            (DateTime From, DateTime To)? range = value switch
            {
                "today" or "hoy" or "hoje" => (today, today.AddDays(1)),
                "yesterday" or "ayer" or "ontem" => (today.AddDays(-1), today),
                "thisweek" or "estasemana" => (StartOfWeek(today), StartOfWeek(today).AddDays(7)),
                "thismonth" or "estemes" or "estemês" => (new DateTime(today.Year, today.Month, 1), new DateTime(today.Year, today.Month, 1).AddMonths(1)),
                "thisyear" or "esteaño" or "esteano" => (new DateTime(today.Year, 1, 1), new DateTime(today.Year + 1, 1, 1)),
                _ => null,
            };

            if (range is null)
            {
                var days = Regex.Match(value, @"^(?<n>\d+)(days|dias|días)$");
                if (days.Success) range = (today.AddDays(-int.Parse(days.Groups["n"].Value, CultureInfo.InvariantCulture)), DateTime.MaxValue);
            }

            if (range is null)
            {
                string op = value.StartsWith(">=") || value.StartsWith("<=") ? value[..2] : value.StartsWith('>') || value.StartsWith('<') ? value[..1] : "";
                if (!ParseDate(value[op.Length..], out var start, out var end)) return null;
                range = op switch
                {
                    ">" => (end, DateTime.MaxValue),
                    ">=" => (start, DateTime.MaxValue),
                    "<" => (DateTime.MinValue, start),
                    "<=" => (DateTime.MinValue, end),
                    _ => (start, end),
                };
            }
            return new DateTerm(range.Value.From, range.Value.To) { Negated = negated };
        }

        /// <summary>«2024» → todo el año; «2024-05» → el mes; «2024-05-17» → el día.</summary>
        private static bool ParseDate(string text, out DateTime start, out DateTime end)
        {
            start = end = default;
            var parts = text.Split('-', '/', '.');
            if (!parts.All(p => int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out _))) return false;
            var n = parts.Select(p => int.Parse(p, CultureInfo.InvariantCulture)).ToArray();
            try
            {
                switch (n.Length)
                {
                    case 1 when n[0] is >= 1900 and <= 2999:
                        start = new DateTime(n[0], 1, 1); end = start.AddYears(1); return true;
                    case 2:
                        start = new DateTime(n[0], n[1], 1); end = start.AddMonths(1); return true;
                    case 3:
                        start = new DateTime(n[0], n[1], n[2]); end = start.AddDays(1); return true;
                }
            }
            catch (ArgumentOutOfRangeException) { }
            return false;
        }

        private static DateTime StartOfWeek(DateTime day) => day.AddDays(-(((int)day.DayOfWeek + 6) % 7));

        protected override bool Matches(ISearchCandidate item) => item.Modified >= _from && item.Modified < _to;
    }
}
