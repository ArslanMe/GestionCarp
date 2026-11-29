using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using GestionCarp.Core.Localization;

namespace GestionCarp.Desktop.Infrastructure;

/// <summary>
/// OCR en Linux con Tesseract (paquete «tesseract-ocr» y el idioma, p. ej. «tesseract-ocr-spa»). Los PDF escaneados se
/// pasan antes a imágenes con pdftoppm (paquete «poppler-utils»).
/// </summary>
public static class OcrService
{
    public const int MaxPdfPages = 15;
    private static string? _languages;
    private static bool _checked;

    /// <summary>Idiomas instalados de Tesseract que se usarán («spa+eng»), o null si no hay Tesseract.</summary>
    public static string? Languages
    {
        get
        {
            if (_checked) return _languages;
            _checked = true;
            try
            {
                using var p = Process.Start(new ProcessStartInfo("tesseract", new[] { "--list-langs" }) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false });
                if (p is null) return null;
                string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
                p.WaitForExit(10_000);
                var installed = output.Split('\n').Select(l => l.Trim()).Where(l => l.Length is >= 3 and <= 12 && !l.Contains(' ')).ToHashSet();
                string preferred = Loc.Current.Language switch { AppLanguage.English => "eng", AppLanguage.Portuguese => "por", _ => "spa" };
                var chosen = new[] { preferred, "spa", "eng", "por" }.Distinct().Where(installed.Contains).ToList();
                _languages = chosen.Count > 0 ? string.Join('+', chosen) : installed.FirstOrDefault(l => l != "osd");
            }
            catch (System.ComponentModel.Win32Exception) { _languages = null; }
            return _languages;
        }
    }

    public static bool IsAvailable => !OperatingSystem.IsWindows() && Languages is not null;

    public static string Recognize(string path)
    {
        if (Languages is not { } langs) return "";
        if (!path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) return Tesseract(path, langs);
        string temp = Path.Combine(Path.GetTempPath(), "gestioncarp-ocr-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            if (!Thumbnailer.Run("pdftoppm", "-png", "-r", "200", "-f", "1", "-l", MaxPdfPages.ToString(), path, Path.Combine(temp, "p"))) return "";
            var sb = new StringBuilder();
            foreach (var page in Directory.GetFiles(temp, "*.png").OrderBy(f => f, StringComparer.Ordinal))
                sb.AppendLine(Tesseract(page, langs));
            return sb.ToString();
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static string Tesseract(string image, string langs)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("tesseract", new[] { image, "stdout", "-l", langs }) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false });
            if (p is null) return "";
            string text = p.StandardOutput.ReadToEnd();
            p.WaitForExit(120_000);
            return p.ExitCode == 0 ? text : "";
        }
        catch (System.ComponentModel.Win32Exception) { return ""; }
    }
}
