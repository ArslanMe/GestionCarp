using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using GestionCarp.Core.Common;

namespace GestionCarp.Desktop.Infrastructure;

/// <summary>
/// Miniaturas para la vista previa en Linux: primero las que ya hizo el gestor de archivos (caché freedesktop en
/// ~/.cache/thumbnails), si no, las crea con ffmpeg (vídeo y carátulas de música) o pdftoppm (primera página de un
/// PDF), si están instalados. Las creadas se guardan en ~/.cache/GestionCarp/miniaturas.
/// </summary>
public static class Thumbnailer
{
    private static readonly string Cache = Path.Combine(
        Environment.GetEnvironmentVariable("XDG_CACHE_HOME") is { Length: > 0 } c ? c : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache"),
        "GestionCarp", "miniaturas");

    /// <summary>Ruta de una imagen PNG con la miniatura, o null si no se pudo.</summary>
    public static string? Get(string path)
    {
        if (OperatingSystem.IsWindows()) return null;
        if (FromFreedesktop(path) is { } cached) return cached;
        try
        {
            var info = new FileInfo(path);
            string key = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(path + "|" + info.Length + "|" + info.LastWriteTimeUtc.Ticks)))[..20];
            string target = Path.Combine(Cache, key + ".png");
            if (File.Exists(target)) return target;
            Directory.CreateDirectory(Cache);
            bool ok = Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase)
                ? Pdf(path, target)
                : MediaFiles.IsVideo(path) ? Ffmpeg(path, target, "00:00:05") || Ffmpeg(path, target, "00:00:00")
                : MediaFiles.Categorize(path) == FileCategory.Audio && Ffmpeg(path, target, null);
            return ok && File.Exists(target) ? target : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Miniatura que ya creó Nautilus, Dolphin, Nemo… (nombre = MD5 del URI del archivo).</summary>
    private static string? FromFreedesktop(string path)
    {
        string root = Path.Combine(Path.GetDirectoryName(Cache)!, "..", "thumbnails");
        string md5 = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(new Uri(Path.GetFullPath(path)).AbsoluteUri))).ToLowerInvariant();
        return new[] { "xx-large", "x-large", "large", "normal" }
            .Select(size => Path.GetFullPath(Path.Combine(root, size, md5 + ".png")))
            .FirstOrDefault(File.Exists);
    }

    private static bool Ffmpeg(string path, string target, string? seek)
    {
        var args = new System.Collections.Generic.List<string> { "-v", "error", "-y" };
        if (seek is not null) { args.Add("-ss"); args.Add(seek); }
        args.AddRange(new[] { "-i", path, "-frames:v", "1", "-vf", "scale=640:-2", target });
        return Run("ffmpeg", args.ToArray());
    }

    private static bool Pdf(string path, string target)
    {
        string prefix = target[..^4];
        if (!Run("pdftoppm", "-png", "-f", "1", "-l", "1", "-singlefile", "-scale-to", "700", path, prefix)) return false;
        return File.Exists(target);
    }

    internal static bool Run(string program, params string[] args)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(program, args) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true });
            if (process is null) return false;
            if (!process.WaitForExit(20_000)) { try { process.Kill(true); } catch (InvalidOperationException) { } return false; }
            return process.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception) { return false; } // no está instalado
    }
}
