using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace GestionCarp.App.Services;

/// <summary>Preferencias del usuario, guardadas en %LocalAppData%\GestionCarp\ajustes.json.</summary>
public sealed class AppSettings
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GestionCarp", "ajustes.json");

    /// <summary>"es", "en" o "pt". Vacío = idioma del sistema.</summary>
    public string Language { get; set; } = "";

    public bool CheckUpdatesOnStartup { get; set; } = true;

    /// <summary>"system" (según Windows), "light" u "dark".</summary>
    public string Theme { get; set; } = "system";

    /// <summary>Dónde busca la pestaña «Buscar». Null = todas las unidades fijas.</summary>
    public List<string>? SearchRoots { get; set; }

    /// <summary>Indexar las memorias USB y tarjetas al conectarlas.</summary>
    public bool SearchRemovable { get; set; } = true;

    /// <summary>Carpetas que no se indexan. Null = las del sistema (Windows, Archivos de programa…).</summary>
    public List<string>? SearchExcludes { get; set; }

    /// <summary>Últimas búsquedas de la pestaña «Buscar» (la más reciente primero).</summary>
    public List<string>? SearchHistory { get; set; }

    /// <summary>Búsquedas favoritas. Null = las de ejemplo.</summary>
    public List<GestionCarp.Core.Search.FavoriteSearch>? SearchFavorites { get; set; }

    /// <summary>Carpetas vigiladas (pestaña «Vigilar»).</summary>
    public List<GestionCarp.Core.Watch.WatchRule> WatchRules { get; set; } = new();

    /// <summary>Vigilancia en pausa.</summary>
    public bool WatchPaused { get; set; }

    /// <summary>Al cerrar la ventana con carpetas vigiladas, seguir en la bandeja del sistema.</summary>
    public bool WatchKeepInTray { get; set; } = true;

    /// <summary>Avisar (globo de la bandeja) cuando se procesan archivos con la ventana oculta.</summary>
    public bool WatchNotify { get; set; } = true;

    /// <summary>Carpeta de mi-antivirus (vacío = buscarlo en los sitios habituales).</summary>
    public string AntivirusFolder { get; set; } = "";

    /// <summary>Últimas carpetas analizadas en el Explorador (para el panel de inicio).</summary>
    public List<string> RecentFolders { get; set; } = new();

    /// <summary>Leer el texto de imágenes y PDF escaneados con el reconocimiento de Windows (OCR).</summary>
    public bool SearchOcr { get; set; }

    /// <summary>Buscar también en el texto de dentro de los documentos («contenido:»).</summary>
    public bool SearchContent { get; set; } = true;

    /// <summary>Copias de seguridad a discos externos (pestaña «Copias»).</summary>
    public List<GestionCarp.Core.Backup.BackupJob> BackupJobs { get; set; } = new();

    /// <summary>Perfiles de exportación del Explorador. Null = los de ejemplo.</summary>
    public List<GestionCarp.Core.Tree.ExportProfile>? ExportProfiles { get; set; }

    /// <summary>Mostrar el panel de vista previa en la pestaña Buscar.</summary>
    public bool SearchPreview { get; set; }

    /// <summary>Ancho del panel de vista previa de Buscar.</summary>
    public double SearchPreviewWidth { get; set; } = 360;

    /// <summary>Guardar una instantánea de la carpeta en cada análisis del Explorador.</summary>
    public bool AutoSnapshots { get; set; } = true;

    /// <summary>El usuario activó «GestionCarp» en el menú contextual del Explorador.</summary>
    public bool ExplorerMenu { get; set; }

    /// <summary>Posición y tamaño de la ventana al cerrarla (en píxeles lógicos). Null = sin guardar.</summary>
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public bool WindowMaximized { get; set; }

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
        }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
