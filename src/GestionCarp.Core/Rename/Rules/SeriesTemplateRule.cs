using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using GestionCarp.Core.Localization;
using GestionCarp.Core.Series;
using GestionCarp.Core.Subtitles;

namespace GestionCarp.Core.Rename.Rules;

/// <summary>
/// Renombra episodios con una plantilla: "{serie} - T{temp:00}E{ep:00} - {titulo}".
/// Detecta temporada y episodio en el nombre (o la temporada en la carpeta "Temporada 2").
/// </summary>
public sealed class SeriesTemplateRule : RenameRule
{
    private static readonly Regex Token = new(@"\{(?<name>[\p{L}]+)(?::(?<fmt>[0#]+))?\}", RegexOptions.CultureInvariant);

    private string _template = "";
    private string _seriesName = "";
    private int _defaultSeason = 1;
    private int? _showId;
    private string _showName = "";

    public SeriesTemplateRule() => _template = DefaultTemplate();

    [JsonIgnore] public override string DisplayName => L.T("rule_series");

    /// <summary>Plantilla con marcadores: {serie} {temp} {ep} {titulo} {n} {nombre}. Admite formato: {ep:00}.</summary>
    public string Template { get => _template; set => SetProperty(ref _template, value ?? ""); }

    /// <summary>Nombre de la serie. Vacío = se deduce del nombre del archivo o de la carpeta.</summary>
    public string SeriesName { get => _seriesName; set => SetProperty(ref _seriesName, value ?? ""); }

    /// <summary>Temporada a usar si no aparece ni en el nombre ni en la carpeta.</summary>
    public int DefaultSeason { get => _defaultSeason; set => SetProperty(ref _defaultSeason, Math.Max(0, value)); }

    /// <summary>Serie elegida en TVMaze: si está, {titulo} usa el título oficial del episodio.</summary>
    public int? ShowId
    {
        get => _showId;
        set { if (SetProperty(ref _showId, value)) OnPropertyChanged(nameof(HasShow)); }
    }

    public string ShowName { get => _showName; set => SetProperty(ref _showName, value ?? ""); }

    [JsonIgnore] public bool HasShow => ShowId is not null;

    [JsonIgnore]
    public override string Summary => (Template.Length == 0 ? L.T("series_sum_empty") : Template)
                                      + (HasShow && ShowName.Length > 0 ? " · " + ShowName : "");

    /// <summary>Plantilla inicial según el idioma.</summary>
    public static string DefaultTemplate() => Loc.Current.Language == AppLanguage.English
        ? "{series} - S{season:00}E{episode:00}"
        : "{serie} - T{temp:00}E{ep:00}";

    protected override string ApplyCore(string text, RenameContext context)
    {
        var match = EpisodeDetector.Match(text)
                    ?? throw new RenameRuleException(L.T("series_no_episode"));

        string folder = Path.GetFileName(Path.GetDirectoryName(context.OriginalPath) ?? "");
        int? folderSeason = EpisodeDetector.SeasonFromFolder(folder);
        int season = match.Info.Season ?? folderSeason ?? DefaultSeason;

        string series = SeriesName.Trim();
        if (series.Length == 0 && HasShow) series = CleanOfficial(ShowName);
        if (series.Length == 0) series = Clean(text[..match.Start]);
        if (series.Length == 0)
        {
            // "Mi Serie/Temporada 2/Cap 5.mkv" → la carpeta de la serie es la superior a la temporada.
            string? dir = Path.GetDirectoryName(context.OriginalPath);
            if (folderSeason is not null) dir = Path.GetDirectoryName(dir ?? "");
            series = Path.GetFileName(dir ?? "");
        }
        string title = Clean(text[match.End..]);
        if (ShowId is int showId && EpisodeGuideCache.Get(showId) is { } guide)
        {
            // Sin temporada en el nombre ni en la carpeta, se prueba también la numeración absoluta (anime).
            string? official = guide.Title(season, match.Info.Episode)
                               ?? (match.Info.Season is null && folderSeason is null ? guide.AbsoluteTitle(match.Info.Episode) : null);
            if (official is not null) title = CleanOfficial(official);
        }

        string result = Token.Replace(Template, m =>
        {
            string format = m.Groups["fmt"].Success ? m.Groups["fmt"].Value : "0";
            return m.Groups["name"].Value.ToLowerInvariant() switch
            {
                "serie" or "series" or "show" or "série" => series,
                "temp" or "temporada" or "season" or "s" => season.ToString(format, CultureInfo.InvariantCulture),
                "ep" or "episodio" or "episode" or "episódio" or "e" => match.Info.Episode.ToString(format, CultureInfo.InvariantCulture),
                "titulo" or "título" or "title" => title,
                "n" => (context.Index + 1).ToString(format, CultureInfo.InvariantCulture),
                "nombre" or "name" or "nome" => text,
                _ => m.Value,
            };
        });
        return NameCleaner.Tidy(result);
    }

    /// <summary>Adapta un título oficial a nombre de archivo: «Parte 1: El fin» → «Parte 1 - El fin».</summary>
    private static string CleanOfficial(string title)
    {
        string result = title.Replace(": ", " - ").Replace(':', '-').Replace('/', '-').Replace('\\', '-');
        result = FileNameValidator.Sanitize(result);
        return NameCleaner.Tidy(result);
    }

    private static string Clean(string part)
    {
        string result = NameCleaner.RemoveBrackets(part);
        result = NameCleaner.RemoveReleaseTags(result);
        result = NameCleaner.ReplaceSeparators(result);
        return NameCleaner.Tidy(result);
    }
}
