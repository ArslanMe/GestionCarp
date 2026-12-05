using GestionCarp.Core.Common;
using GestionCarp.Core.Organize;

namespace GestionCarp.Core.Watch;

/// <summary>
/// Una carpeta vigilada: lo que llega a ella (que cumpla los filtros) se renombra con un preset y/o se organiza
/// en subcarpetas, automáticamente.
/// </summary>
public sealed class WatchRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public string Folder { get; set; } = "";
    public bool IncludeSubfolders { get; set; }

    /// <summary>Solo estos archivos, por ejemplo «*.jpg; *.mp4». Vacío = todos.</summary>
    public string Patterns { get; set; } = "";

    /// <summary>Segundos sin cambios antes de tocar un archivo (para no mover descargas a medias).</summary>
    public int DelaySeconds { get; set; } = 10;

    /// <summary>Preset del renombrador que se aplica primero. Vacío = no se renombra.</summary>
    public string RenamePreset { get; set; } = "";

    public bool Organize { get; set; } = true;
    public string Template { get; set; } = "{tipo}";

    /// <summary>Carpeta donde se organizan. Vacío = dentro de la propia carpeta vigilada.</summary>
    public string Destination { get; set; } = "";

    public OrganizeAction OrganizeAction { get; set; } = OrganizeAction.Move;

    /// <summary>Pasar lo que llega por mi-antivirus antes de renombrarlo u organizarlo.</summary>
    public bool ScanWithAntivirus { get; set; }

    /// <summary>Que el antivirus aparte a su cuarentena lo detectado (si no, solo se deja sin tocar).</summary>
    public bool AntivirusQuarantine { get; set; } = true;

    /// <summary>Limpieza programada: revisar una vez al día lo que lleva mucho sin usarse.</summary>
    public bool CleanupEnabled { get; set; }

    /// <summary>Días sin crearse ni modificarse para considerarlo olvidado.</summary>
    public int CleanupDays { get; set; } = 90;

    /// <summary>true = mandarlo a la Papelera solo; false = solo avisar.</summary>
    public bool CleanupToRecycleBin { get; set; }

    /// <summary>Última revisión (para hacerla una vez al día).</summary>
    public DateTime? LastCleanup { get; set; }

    public string EffectiveDestination => string.IsNullOrWhiteSpace(Destination) ? Folder : Destination;

    public bool HasAction => Organize || RenamePreset.Trim().Length > 0;

    /// <summary>Hay algo que hacer: procesar lo que llega o la limpieza programada.</summary>
    public bool IsActive => Enabled && (HasAction || CleanupEnabled);

    /// <summary>¿Este archivo le interesa a la regla? (filtros, subcarpetas y archivos temporales).</summary>
    public bool Accepts(string path)
    {
        if (Folder.Length == 0 || WatchFiles.IsTemporary(path)) return false;
        string? dir = Path.GetDirectoryName(path);
        if (dir is null) return false;
        string root = Path.TrimEndingDirectorySeparator(Folder);
        bool direct = string.Equals(Path.TrimEndingDirectorySeparator(dir), root, StringComparison.OrdinalIgnoreCase);
        bool below = dir.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        if (!direct && !(IncludeSubfolders && below)) return false;

        // Si se organiza dentro de la carpeta vigilada con subcarpetas, lo que ya está en la carpeta de destino
        // de la plantilla lo detecta el organizador como «ya en su sitio».
        var patterns = WildcardPattern.ParseList(Patterns);
        if (patterns.Count == 0) return true;
        string name = Path.GetFileName(path);
        return patterns.Any(p => p.IsMatch(name));
    }
}

public static class WatchFiles
{
    /// <summary>Extensiones de descargas o copias a medias (Chrome, Firefox, Edge, qBittorrent, µTorrent…).</summary>
    private static readonly HashSet<string> TemporaryExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".crdownload", ".part", ".partial", ".download", ".opdownload", ".tmp", ".temp", ".!ut", ".!qb", ".!bt",
        ".aria2", ".dtapart", ".filepart", ".bc!", ".td", ".xltd", ".lock",
    };

    public static bool IsTemporary(string path)
    {
        string name = Path.GetFileName(path);
        if (name.Length == 0 || name.StartsWith("~$", StringComparison.Ordinal) || name.StartsWith('.')) return true;
        if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) || name.Equals("thumbs.db", StringComparison.OrdinalIgnoreCase)) return true;
        return TemporaryExtensions.Contains(Path.GetExtension(name));
    }
}
