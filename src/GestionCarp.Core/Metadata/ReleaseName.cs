using System.Globalization;
using System.Text.RegularExpressions;

namespace GestionCarp.Core.Metadata;

/// <summary>Título, año y calidad sacados de un nombre de descarga.</summary>
public sealed record ReleaseInfo(string Title, int? Year, string? Quality);

/// <summary>
/// Entiende nombres de descarga de películas: «The.Matrix.1999.1080p.BluRay.x264-GRUPO» → «The Matrix» (1999), 1080p.
/// </summary>
public static class ReleaseName
{
    private static readonly Regex Quality = new(@"\b(2160p|1080p|1080i|720p|576p|480p|4k|uhd)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Palabras que marcan el final del título (fuente, códec, audio, edición…).</summary>
    private static readonly Regex Junk = new(
        @"\b(2160p|1080p|1080i|720p|576p|480p|4k|uhd|hdr10?|dv|bluray|blu-ray|bdrip|brrip|bdremux|remux|web-?dl|web-?rip|webrip|web|hdtv|hdrip|dvdrip|dvdscr|dvd|hdcam|cam|ts|" +
        @"x264|x265|h\.?264|h\.?265|hevc|avc|xvid|divx|10bit|8bit|aac(2\.0)?|ac3|dts(-hd)?|truehd|atmos|ddp?5\.1|dd5\.1|5\.1|7\.1|mp3|" +
        @"proper|repack|extended|unrated|remastered|directors\.?cut|limited|internal|multi|dual|latino|castellano|spanish|español|subs?|vose|nf|amzn|dsnp|hmax|atvp)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex YearPattern = new(@"(?<![0-9])[\(\[]?(19[2-9]\d|20[0-4]\d)[\)\]]?(?![0-9p])", RegexOptions.CultureInvariant);

    public static ReleaseInfo Parse(string name)
    {
        string text = name;
        // Grupo al principio: «[Grupo] Título…».
        text = Regex.Replace(text, @"^\s*\[[^\]]*\]\s*", "");
        // Si no hay espacios, los puntos y guiones bajos son separadores.
        if (!text.Contains(' ') || text.Count(c => c is '.' or '_') >= 3)
            text = Regex.Replace(text, @"(?<!\b[A-Za-z])[._]|[._](?![A-Za-z]\b)", " ");
        text = text.Replace('_', ' ');

        string? quality = Quality.Match(text) is { Success: true } q ? q.Value.ToLowerInvariant() : null;
        if (quality is "4k" or "uhd") quality = "2160p";

        // El año que va después del título (no al principio: «2001 Odisea…» es parte del título).
        int? year = null;
        int cut = text.Length;
        foreach (Match m in YearPattern.Matches(text))
        {
            if (m.Index == 0) continue;
            year = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            cut = m.Index;
            break;
        }
        var junk = Junk.Match(text);
        if (junk.Success && junk.Index > 0 && junk.Index < cut) cut = junk.Index;
        // Episodios de series: lo que sigue a «S01E02» no es el título.
        var episode = Regex.Match(text, @"\b[Ss]\d{1,2}[Ee]\d{1,3}\b");
        if (episode.Success && episode.Index > 0 && episode.Index < cut) cut = episode.Index;

        string title = text[..cut];
        title = Regex.Replace(title, @"[\s\-\(\[\{]+$", "");
        title = Regex.Replace(title, @"\s{2,}", " ").Trim();
        if (title.Length == 0) title = name.Trim();
        // Todo en minúsculas o mayúsculas → «Tipo Título».
        if (title == title.ToLowerInvariant() || title == title.ToUpperInvariant())
            title = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(title.ToLowerInvariant());
        return new ReleaseInfo(title, year, quality);
    }

    /// <summary>¿Parece un nombre de descarga (y no un título normal)?</summary>
    public static bool LooksLikeRelease(string text)
        => (!text.Contains(' ') && text.Count(c => c == '.') >= 2) || Junk.IsMatch(text);
}
