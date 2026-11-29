using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text.Json;

namespace GestionCarp.Core.Series;

/// <summary>Una serie encontrada en TVMaze.</summary>
public sealed record ShowInfo(int Id, string Name, int? Year, string? Network, string? Language, string? Status);

/// <summary>Títulos oficiales de los episodios de una serie.</summary>
public sealed class EpisodeGuide
{
    private readonly Dictionary<(int Season, int Episode), string> _bySeasonEpisode;
    private readonly List<string> _inOrder;

    public EpisodeGuide(int showId, string showName, IEnumerable<(int Season, int Episode, string Title)> episodes)
    {
        ShowId = showId;
        ShowName = showName;
        var list = episodes.OrderBy(e => e.Season).ThenBy(e => e.Episode).ToList();
        _bySeasonEpisode = new Dictionary<(int, int), string>();
        foreach (var e in list) _bySeasonEpisode.TryAdd((e.Season, e.Episode), e.Title);
        _inOrder = list.Select(e => e.Title).ToList();
    }

    public int ShowId { get; }
    public string ShowName { get; }
    public int Count => _inOrder.Count;

    public string? Title(int season, int episode)
        => _bySeasonEpisode.TryGetValue((season, episode), out var title) ? title : null;

    /// <summary>Numeración absoluta (habitual en anime): el episodio 105 es el 105.º de la serie.</summary>
    public string? AbsoluteTitle(int number)
        => number >= 1 && number <= _inOrder.Count ? _inOrder[number - 1] : null;
}

/// <summary>Guías de episodios ya descargadas en esta sesión.</summary>
public static class EpisodeGuideCache
{
    private static readonly ConcurrentDictionary<int, EpisodeGuide> Guides = new();

    public static EpisodeGuide? Get(int showId) => Guides.TryGetValue(showId, out var guide) ? guide : null;

    public static void Set(EpisodeGuide guide) => Guides[guide.ShowId] = guide;
}

/// <summary>
/// Cliente mínimo de la API pública de TVMaze (https://www.tvmaze.com/api): gratuita y sin clave.
/// Los títulos están en el idioma original de la serie (normalmente inglés). Datos con licencia CC BY-SA.
/// </summary>
public static class TvMazeClient
{
    private const string BaseUrl = "https://api.tvmaze.com";

    public static async Task<List<ShowInfo>> SearchAsync(HttpClient http, string query, CancellationToken cancellationToken = default)
    {
        string json = await GetAsync(http, $"{BaseUrl}/search/shows?q={Uri.EscapeDataString(query.Trim())}", cancellationToken);
        return ParseSearch(json);
    }

    public static async Task<EpisodeGuide> GetEpisodesAsync(HttpClient http, int showId, string showName, CancellationToken cancellationToken = default)
    {
        string json = await GetAsync(http, $"{BaseUrl}/shows/{showId}/episodes", cancellationToken);
        var guide = ParseEpisodes(showId, showName, json);
        EpisodeGuideCache.Set(guide);
        return guide;
    }

    private static async Task<string> GetAsync(HttpClient http, string url, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    public static List<ShowInfo> ParseSearch(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var result = new List<ShowInfo>();
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return result;
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            if (!item.TryGetProperty("show", out var show) || show.ValueKind != JsonValueKind.Object) continue;
            if (!show.TryGetProperty("id", out var idElement) || !idElement.TryGetInt32(out int id)) continue;
            string name = Text(show, "name") ?? "";
            if (name.Length == 0) continue;

            string? premiered = Text(show, "premiered");
            int? year = premiered is { Length: >= 4 } && int.TryParse(premiered[..4], out int y) ? y : null;
            string? network = NestedName(show, "network") ?? NestedName(show, "webChannel");
            result.Add(new ShowInfo(id, name, year, network, Text(show, "language"), Text(show, "status")));
        }
        return result;
    }

    public static EpisodeGuide ParseEpisodes(int showId, string showName, string json)
    {
        using var doc = JsonDocument.Parse(json);
        var episodes = new List<(int, int, string)>();
        if (doc.RootElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                if (Text(e, "type") is { } type && type != "regular") continue; // sin especiales
                if (!e.TryGetProperty("season", out var s) || !s.TryGetInt32(out int season)) continue;
                if (!e.TryGetProperty("number", out var n) || !n.TryGetInt32(out int number)) continue;
                string title = Text(e, "name") ?? "";
                if (title.Length > 0) episodes.Add((season, number, title));
            }
        }
        return new EpisodeGuide(showId, showName, episodes);
    }

    private static string? Text(JsonElement element, string property)
        => element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string? NestedName(JsonElement element, string property)
        => element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Object ? Text(value, "name") : null;
}
