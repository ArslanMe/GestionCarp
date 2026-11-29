using System.Globalization;
using System.Text.RegularExpressions;
using GestionCarp.Core.Common;
using GestionCarp.Core.Compare;
using GestionCarp.Core.Localization;
using GestionCarp.Core.Metadata;
using GestionCarp.Core.Rename;

namespace GestionCarp.Core.Organize;

public enum OrganizeAction
{
    Move,
    Copy,
}

public enum OrganizeStatus
{
    /// <summary>Se moverá o copiará.</summary>
    Ready,
    /// <summary>Se moverá con otro nombre porque ya había uno igual.</summary>
    Renamed,
    /// <summary>Ya está en su sitio.</summary>
    InPlace,
    /// <summary>No se hará (conflicto con «Omitir» o error).</summary>
    Skipped,
    Error,
}

public sealed class OrganizeOptions
{
    public string Destination { get; set; } = "";

    /// <summary>Plantilla de carpetas: «{año}/{mes}», «{tipo}», «{artista}/{album}»…</summary>
    public string Template { get; set; } = "{año}/{mes}";

    public OrganizeAction Action { get; set; } = OrganizeAction.Move;

    /// <summary>Si ya existe un archivo con ese nombre: true = «foto (2).jpg»; false = no se mueve.</summary>
    public bool NumberConflicts { get; set; } = true;

    /// <summary>Usar la fecha en que se tomó la foto o se grabó el vídeo (si no, la de modificación).</summary>
    public bool UseMediaDate { get; set; } = true;
}

public sealed class OrganizeItem
{
    public required string Source { get; init; }
    public required string Target { get; set; }
    public OrganizeStatus Status { get; set; }
    public string? Message { get; set; }

    /// <summary>Carpeta de destino relativa (para mostrarla).</summary>
    public required string RelativeFolder { get; init; }
}

/// <summary>Ordena archivos en carpetas según una plantilla (por fecha, tipo, extensión, cámara, artista...).</summary>
public static class Organizer
{
    private static readonly Regex Token = new(@"\{(?<name>[\p{L}_]+)(?::(?<fmt>[^}]+))?\}", RegexOptions.CultureInvariant);

    /// <summary>Plantillas de ejemplo: (clave de texto, plantilla en español, en inglés, en portugués).</summary>
    public static readonly IReadOnlyList<(string Key, string Es, string En, string Pt)> Presets = new[]
    {
        ("org_preset_year_month", "{año}/{mes}", "{year}/{month}", "{ano}/{mes}"),
        ("org_preset_year_month_name", "{año}/{mes} - {nombremes}", "{year}/{month} - {monthname}", "{ano}/{mes} - {nomemes}"),
        ("org_preset_year", "{año}", "{year}", "{ano}"),
        ("org_preset_day", "{año}/{año}-{mes}-{dia}", "{year}/{year}-{month}-{day}", "{ano}/{ano}-{mes}-{dia}"),
        ("org_preset_type", "{tipo}", "{type}", "{tipo}"),
        ("org_preset_type_year", "{tipo}/{año}", "{type}/{year}", "{tipo}/{ano}"),
        ("org_preset_ext", "{ext}", "{ext}", "{ext}"),
        ("org_preset_camera", "{camara}/{año}", "{camera}/{year}", "{camera}/{ano}"),
        ("org_preset_music", "{artista}/{album}", "{artist}/{album}", "{artista}/{album}"),
    };

    public static string PresetTemplate((string Key, string Es, string En, string Pt) preset) => Loc.Current.Language switch
    {
        AppLanguage.English => preset.En,
        AppLanguage.Portuguese => preset.Pt,
        _ => preset.Es,
    };

    /// <summary>Calcula dónde iría cada archivo. No toca el disco (solo lee fechas y metadatos).</summary>
    public static List<OrganizeItem> Plan(IReadOnlyList<string> files, OrganizeOptions options, CancellationToken cancellationToken = default)
    {
        var items = new List<OrganizeItem>(files.Count);
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sources = new HashSet<string>(files, StringComparer.OrdinalIgnoreCase);

        foreach (var file in files.OrderBy(f => f, NaturalStringComparer.Instance))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string folder;
            try
            {
                folder = ResolveFolder(file, options);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                items.Add(new OrganizeItem { Source = file, Target = file, RelativeFolder = "", Status = OrganizeStatus.Error, Message = ex.Message });
                continue;
            }

            string targetFolder = Path.Combine(new[] { options.Destination }.Concat(folder.Split('/', StringSplitOptions.RemoveEmptyEntries)).ToArray());
            string target = Path.Combine(targetFolder, Path.GetFileName(file));
            var item = new OrganizeItem { Source = file, Target = target, RelativeFolder = folder };
            items.Add(item);

            if (string.Equals(Path.GetFullPath(file), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
            {
                item.Status = OrganizeStatus.InPlace;
                item.Message = L.T("org_in_place");
                taken.Add(target);
                continue;
            }

            if (taken.Contains(target) || ((File.Exists(target) || Directory.Exists(target)) && !sources.Contains(target)))
            {
                if (!options.NumberConflicts)
                {
                    item.Status = OrganizeStatus.Skipped;
                    item.Message = L.T("org_conflict_skip");
                    continue;
                }
                item.Target = FreeName(target, taken, sources);
                item.Status = OrganizeStatus.Renamed;
                item.Message = L.F("org_conflict_renamed", Path.GetFileName(item.Target));
            }
            else if (target.Length > FileNameValidator.MaxPathLength)
            {
                item.Message = L.T("plan_long_path");
            }
            taken.Add(item.Target);
        }
        return items;
    }

    /// <summary>«foto.jpg» → «foto (2).jpg», «foto (3).jpg»… el primero libre.</summary>
    private static string FreeName(string target, HashSet<string> taken, HashSet<string> sources)
    {
        string folder = Path.GetDirectoryName(target)!;
        string stem = Path.GetFileNameWithoutExtension(target);
        string ext = Path.GetExtension(target);
        for (int n = 2; ; n++)
        {
            string candidate = Path.Combine(folder, $"{stem} ({n}){ext}");
            if (!taken.Contains(candidate) && ((!File.Exists(candidate) && !Directory.Exists(candidate)) || sources.Contains(candidate)))
                return candidate;
        }
    }

    /// <summary>Aplica la plantilla a un archivo: «{año}/{mes}» → «2023/07».</summary>
    public static string ResolveFolder(string file, OrganizeOptions options)
    {
        var info = new FileInfo(file);
        var meta = options.UseMediaDate || options.Template.Contains('{') ? MetadataReader.Read(file) : MediaMetadata.Empty;
        DateTime date = options.UseMediaDate && meta.DateTaken is DateTime taken ? taken : info.LastWriteTime;
        var culture = Loc.Current.Culture;
        string unknown = L.T("org_unknown");

        string Value(string token, string? format) => token.ToLowerInvariant() switch
        {
            "año" or "ano" or "year" => date.ToString(format ?? "yyyy", CultureInfo.InvariantCulture),
            "mes" or "month" => date.ToString(format ?? "MM", CultureInfo.InvariantCulture),
            "dia" or "día" or "day" => date.ToString(format ?? "dd", CultureInfo.InvariantCulture),
            "nombremes" or "nomemes" or "monthname" => culture.TextInfo.ToTitleCase(date.ToString("MMMM", culture)),
            "fecha" or "date" or "data" => date.ToString(format ?? "yyyy-MM-dd", CultureInfo.InvariantCulture),
            "tipo" or "type" => L.T(CategoryKey(MediaFiles.Categorize(file))),
            "ext" or "extension" or "extensión" or "extensao" => info.Extension.TrimStart('.').ToUpperInvariant() is { Length: > 0 } e ? e : unknown,
            "camara" or "cámara" or "camera" or "câmera" => meta.Camera ?? unknown,
            "artista" or "artist" => meta.Artist ?? unknown,
            "album" or "álbum" => meta.Album ?? unknown,
            "genero" or "género" or "genre" or "gênero" => meta.Genre ?? unknown,
            _ => "{" + token + "}",
        };

        string resolved = Token.Replace(options.Template.Replace('\\', '/'), m =>
            Value(m.Groups["name"].Value, m.Groups["fmt"].Success ? m.Groups["fmt"].Value : null).Replace('/', '-').Replace('\\', '-'));

        // Cada nivel de carpeta debe ser un nombre válido en Windows.
        var segments = resolved.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => NameCleaner.Tidy(FileNameValidator.Sanitize(s.Trim(), "-")))
            .Select(s => s.Length == 0 ? unknown : s);
        return string.Join('/', segments);
    }

    public static string CategoryKey(FileCategory category) => category switch
    {
        FileCategory.Video => "cat_video",
        FileCategory.Audio => "cat_audio_short",
        FileCategory.Image => "cat_image",
        FileCategory.Subtitle => "cat_subtitle",
        FileCategory.Document => "cat_document",
        FileCategory.Archive => "cat_archive_short",
        FileCategory.Program => "cat_program",
        _ => "cat_other",
    };

    /// <summary>
    /// Ejecuta el plan: crea las carpetas que falten y mueve (o copia) los archivos. Opcionalmente borra las
    /// carpetas de origen que queden vacías. Todo queda en un lote que se puede deshacer.
    /// </summary>
    public static RenameResult Execute(IReadOnlyList<OrganizeItem> plan, OrganizeAction action, string sourceRoot,
        bool removeEmptyFolders, string description, IProgress<int>? progress = null, CancellationToken cancellationToken = default)
    {
        var todo = plan.Where(p => p.Status is OrganizeStatus.Ready or OrganizeStatus.Renamed).ToList();
        if (action == OrganizeAction.Copy)
            return FolderCopier.CopyMissing(todo.Select(p => (p.Source, p.Target)).ToList(), description, progress, cancellationToken);

        var created = new List<string>();
        try
        {
            foreach (var folder in todo.Select(p => Path.GetDirectoryName(p.Target)!).Distinct(StringComparer.OrdinalIgnoreCase))
                CreateFolder(folder, created);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            RemoveEmpty(created);
            return new RenameResult { Success = false, Error = L.F("org_failed", ex.Message) };
        }

        var result = RenameExecutor.Execute(todo.Select(p => new RenameOperation(p.Source, p.Target, false)), description);
        if (!result.Success)
        {
            RemoveEmpty(created);
            return result;
        }

        var removed = new List<string>();
        if (removeEmptyFolders && Directory.Exists(sourceRoot))
        {
            // De dentro hacia fuera, sin tocar la carpeta raíz ni las de destino.
            var candidates = todo.Select(p => Path.GetDirectoryName(p.Source)!)
                .SelectMany(Ancestors(sourceRoot))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(d => d.Length);
            foreach (var dir in candidates)
            {
                try
                {
                    if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
                    {
                        Directory.Delete(dir);
                        removed.Add(dir);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }

        result.Batch!.CreatedPaths = created;
        result.Batch.RemovedFolders = removed;
        return result;
    }

    /// <summary>Carpetas entre <paramref name="dir"/> y la raíz (sin incluir la raíz).</summary>
    private static Func<string, IEnumerable<string>> Ancestors(string root) => dir =>
    {
        var list = new List<string>();
        string rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        string? current = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir));
        while (current is not null && current.Length > rootFull.Length && current.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
        {
            list.Add(current);
            current = Path.GetDirectoryName(current);
        }
        return list;
    };

    private static void CreateFolder(string folder, List<string> created)
    {
        var missing = new Stack<string>();
        for (string? d = folder; d is not null && !Directory.Exists(d); d = Path.GetDirectoryName(d)) missing.Push(d);
        while (missing.Count > 0)
        {
            string d = missing.Pop();
            Directory.CreateDirectory(d);
            created.Add(d);
        }
    }

    internal static void RemoveEmpty(IReadOnlyList<string> folders)
    {
        for (int i = folders.Count - 1; i >= 0; i--)
        {
            try
            {
                if (Directory.Exists(folders[i]) && !Directory.EnumerateFileSystemEntries(folders[i]).Any())
                    Directory.Delete(folders[i]);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
