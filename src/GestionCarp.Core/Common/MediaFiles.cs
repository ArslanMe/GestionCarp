namespace GestionCarp.Core.Common;

/// <summary>Clasifica archivos de vídeo y de subtítulos por su extensión.</summary>
public static class MediaFiles
{
    public static readonly IReadOnlySet<string> VideoExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".avi", ".mov", ".wmv", ".m4v", ".webm", ".ts", ".m2ts", ".flv",
        ".mpg", ".mpeg", ".3gp", ".ogv", ".divx", ".rmvb", ".vob"
    };

    public static readonly IReadOnlySet<string> SubtitleExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".srt", ".ass", ".ssa", ".sub", ".idx", ".vtt", ".sup", ".smi", ".usf"
    };

    public static readonly IReadOnlySet<string> AudioExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".flac", ".m4a", ".aac", ".ogg", ".opus", ".wav", ".wma", ".aiff", ".alac", ".ape", ".m4b",
    };

    public static readonly IReadOnlySet<string> ImageExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".heic", ".heif", ".tif", ".tiff", ".svg", ".ico", ".raw", ".cr2", ".nef", ".arw", ".dng",
    };

    public static readonly IReadOnlySet<string> DocumentExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".odt", ".ods", ".odp", ".txt", ".rtf", ".md", ".csv", ".epub", ".mobi",
    };

    public static readonly IReadOnlySet<string> ArchiveExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".rar", ".7z", ".tar", ".gz", ".bz2", ".xz", ".iso", ".img", ".cab",
    };

    public static readonly IReadOnlySet<string> ProgramExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".msi", ".dll", ".bat", ".cmd", ".ps1", ".apk", ".jar", ".appx", ".msix",
    };

    public static bool IsVideo(string path) => VideoExtensions.Contains(Path.GetExtension(path));

    public static bool IsSubtitle(string path) => SubtitleExtensions.Contains(Path.GetExtension(path));

    public static FileCategory Categorize(string path)
    {
        string ext = Path.GetExtension(path);
        if (VideoExtensions.Contains(ext)) return FileCategory.Video;
        if (AudioExtensions.Contains(ext)) return FileCategory.Audio;
        if (ImageExtensions.Contains(ext)) return FileCategory.Image;
        if (SubtitleExtensions.Contains(ext)) return FileCategory.Subtitle;
        if (DocumentExtensions.Contains(ext)) return FileCategory.Document;
        if (ArchiveExtensions.Contains(ext)) return FileCategory.Archive;
        if (ProgramExtensions.Contains(ext)) return FileCategory.Program;
        return FileCategory.Other;
    }
}

/// <summary>Tipo general de un archivo, para las estadísticas.</summary>
public enum FileCategory
{
    Video,
    Audio,
    Image,
    Subtitle,
    Document,
    Archive,
    Program,
    Other,
}
