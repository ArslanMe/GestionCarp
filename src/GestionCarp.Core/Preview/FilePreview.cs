using System.Globalization;
using System.Text;
using GestionCarp.Core.Common;
using GestionCarp.Core.Localization;
using GestionCarp.Core.Metadata;

namespace GestionCarp.Core.Preview;

public enum PreviewKind
{
    None,
    Folder,
    Image,
    Video,
    Audio,
    Text,
    Other,
}

/// <summary>Un dato de la ficha de la vista previa: «Tamaño: 1,2 GB».</summary>
public sealed record PreviewDetail(string Label, string Value);

/// <summary>Lo que se puede saber de un archivo para la vista previa, sin depender de la interfaz.</summary>
public static class FilePreview
{
    /// <summary>Extensiones que se muestran como texto (además de los subtítulos de texto).</summary>
    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".nfo", ".log", ".csv", ".tsv", ".json", ".xml", ".yml", ".yaml", ".ini", ".cfg", ".conf", ".toml",
        ".html", ".htm", ".css", ".js", ".ts", ".cs", ".py", ".java", ".c", ".cpp", ".h", ".sql", ".ps1", ".bat", ".cmd", ".sh",
        ".srt", ".ass", ".ssa", ".vtt", ".smi", ".usf", ".sub", ".cue", ".m3u", ".m3u8", ".reg", ".gitignore",
    };

    /// <summary>Imágenes que WPF puede abrir directamente (las demás se muestran con la miniatura de Windows).</summary>
    public static readonly IReadOnlySet<string> DirectImageExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".tif", ".tiff", ".ico", ".webp", ".heic", ".heif", ".jfif",
    };

    public static PreviewKind Detect(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return PreviewKind.None;
        if (Directory.Exists(path)) return PreviewKind.Folder;
        if (!File.Exists(path)) return PreviewKind.None;
        string ext = Path.GetExtension(path);
        if (TextExtensions.Contains(ext)) return PreviewKind.Text;
        return MediaFiles.Categorize(path) switch
        {
            FileCategory.Image => PreviewKind.Image,
            FileCategory.Video => PreviewKind.Video,
            FileCategory.Audio => PreviewKind.Audio,
            _ => PreviewKind.Other,
        };
    }

    /// <summary>
    /// Lee el principio de un archivo de texto. Detecta UTF-8/UTF-16 (con o sin BOM); si no es UTF-8 válido,
    /// lo lee como Latin-1 (los subtítulos antiguos en español suelen estar así).
    /// </summary>
    public static string ReadText(string path, int maxChars = 60_000)
    {
        byte[] bytes;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            int length = (int)Math.Min(stream.Length, maxChars * 2L);
            bytes = new byte[length];
            int read = 0;
            while (read < length)
            {
                int n = stream.Read(bytes, read, length - read);
                if (n == 0) break;
                read += n;
            }
            if (read < length) Array.Resize(ref bytes, read);
        }

        string text = Decode(bytes);
        bool cut = text.Length > maxChars;
        if (cut) text = text[..maxChars];
        text = text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\0", "");
        return cut ? text + "\n…" : text;
    }

    public static string Decode(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        // UTF-8 estricto; si el trozo leído se cortó en medio de un carácter, se prueba quitando hasta 3 bytes.
        var strict = new UTF8Encoding(false, throwOnInvalidBytes: true);
        for (int trim = 0; trim <= Math.Min(3, bytes.Length); trim++)
        {
            try { return strict.GetString(bytes, 0, bytes.Length - trim); }
            catch (DecoderFallbackException) { }
        }
        return Encoding.Latin1.GetString(bytes);
    }

    /// <summary>La ficha del archivo o la carpeta: tamaño, fechas y lo que digan sus metadatos.</summary>
    public static List<PreviewDetail> Details(string path)
    {
        var culture = Loc.Current.Culture;
        var list = new List<PreviewDetail>();
        if (Directory.Exists(path))
        {
            var dir = new DirectoryInfo(path);
            int files = 0, folders = 0;
            try
            {
                foreach (var entry in dir.EnumerateFileSystemInfos())
                {
                    if (entry is DirectoryInfo) folders++; else files++;
                    if (files + folders > 100_000) break;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            list.Add(new PreviewDetail(L.T("prev_type"), L.T("prev_folder")));
            list.Add(new PreviewDetail(L.T("prev_contents"), L.F("prev_contents_value", files, folders)));
            list.Add(new PreviewDetail(L.T("prev_modified"), dir.LastWriteTime.ToString("g", culture)));
            list.Add(new PreviewDetail(L.T("prev_created"), dir.CreationTime.ToString("g", culture)));
            return list;
        }

        var info = new FileInfo(path);
        if (!info.Exists) return list;
        string ext = info.Extension.TrimStart('.').ToUpperInvariant();
        list.Add(new PreviewDetail(L.T("prev_type"), ext.Length > 0 ? L.F("prev_type_value", L.T(Organize.Organizer.CategoryKey(MediaFiles.Categorize(path))), ext) : L.T("cat_other")));
        list.Add(new PreviewDetail(L.T("prev_size"), $"{SizeFormatter.Format(info.Length)} ({info.Length.ToString("N0", culture)} bytes)"));
        list.Add(new PreviewDetail(L.T("prev_modified"), info.LastWriteTime.ToString("g", culture)));
        list.Add(new PreviewDetail(L.T("prev_created"), info.CreationTime.ToString("g", culture)));

        var kind = Detect(path);
        {
            MediaMetadata meta;
            try { meta = MetadataReader.Read(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { meta = MediaMetadata.Empty; }
            if (meta.Width is int w && meta.Height is int h) list.Add(new PreviewDetail(L.T("prev_resolution"), $"{w} × {h}"));
            if (meta.Duration is { } d) list.Add(new PreviewDetail(L.T("prev_duration"), FormatDuration(d)));
            if (meta.DateTaken is { } taken) list.Add(new PreviewDetail(L.T(kind switch { PreviewKind.Image => "prev_taken", PreviewKind.Video or PreviewKind.Audio => "prev_recorded", _ => "prev_doc_created" }), taken.ToString("g", culture)));
            if (meta.Camera is { } camera) list.Add(new PreviewDetail(L.T("prev_camera"), camera));
            if (meta.Title is { Length: > 0 } title) list.Add(new PreviewDetail(L.T("prev_title"), title));
            if (meta.Artist is { Length: > 0 } artist) list.Add(new PreviewDetail(L.T("prev_artist"), artist));
            if (meta.Album is { Length: > 0 } album) list.Add(new PreviewDetail(L.T("prev_album"), album + (meta.Year is int y ? $" ({y})" : "")));
            if (meta.Author is { Length: > 0 } author) list.Add(new PreviewDetail(L.T("prev_author"), author));
            if (meta.Pages is int pages) list.Add(new PreviewDetail(L.T("prev_pages"), pages.ToString(culture)));
        }
        return list;
    }

    public static string FormatDuration(TimeSpan d)
        => d.TotalHours >= 1
            ? $"{(int)d.TotalHours}:{d.Minutes:00}:{d.Seconds:00}"
            : $"{d.Minutes}:{d.Seconds:00}";
}
