using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using GestionCarp.Core.Series;

namespace GestionCarp.App.Services;

/// <summary>Acceso a TVMaze desde la aplicación (una sola conexión HTTP reutilizada).</summary>
public static class TvMazeService
{
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("GestionCarp/" + AppInfo.VersionText);
        return client;
    }

    public static Task<List<ShowInfo>> SearchAsync(string query, CancellationToken ct = default)
        => TvMazeClient.SearchAsync(Http, query, ct);

    /// <summary>Descarga (o reutiliza) la guía de episodios de una serie.</summary>
    public static async Task<EpisodeGuide> GetGuideAsync(int showId, string showName, CancellationToken ct = default)
        => EpisodeGuideCache.Get(showId) ?? await TvMazeClient.GetEpisodesAsync(Http, showId, showName, ct);
}
