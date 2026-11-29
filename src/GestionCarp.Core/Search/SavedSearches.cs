namespace GestionCarp.Core.Search;

/// <summary>Una búsqueda guardada en favoritas.</summary>
public sealed class FavoriteSearch
{
    public string Name { get; set; } = "";
    public string Query { get; set; } = "";
    public bool MatchPath { get; set; }
}

/// <summary>Historial y favoritas de la pestaña Buscar.</summary>
public static class SavedSearches
{
    public const int MaxHistory = 30;

    /// <summary>Añade al principio del historial, sin repetidos y con un máximo de entradas.</summary>
    public static List<string> AddToHistory(IEnumerable<string>? history, string query)
    {
        var list = (history ?? Enumerable.Empty<string>()).ToList();
        query = query.Trim();
        if (query.Length == 0) return list;
        list.RemoveAll(q => string.Equals(q, query, StringComparison.OrdinalIgnoreCase));
        // Si se fue escribiendo («lo», «los», «lost»), solo se guarda la búsqueda final.
        list.RemoveAll(q => query.StartsWith(q, StringComparison.OrdinalIgnoreCase) && q.Length < query.Length);
        list.Insert(0, query);
        if (list.Count > MaxHistory) list.RemoveRange(MaxHistory, list.Count - MaxHistory);
        return list;
    }

    /// <summary>Guarda (o sustituye por nombre) una favorita.</summary>
    public static List<FavoriteSearch> SaveFavorite(IEnumerable<FavoriteSearch>? favorites, FavoriteSearch favorite)
    {
        var list = (favorites ?? Enumerable.Empty<FavoriteSearch>()).ToList();
        int index = list.FindIndex(f => string.Equals(f.Name, favorite.Name, StringComparison.CurrentCultureIgnoreCase));
        if (index >= 0) list[index] = favorite; else list.Add(favorite);
        return list;
    }

    /// <summary>Favoritas de ejemplo para empezar (búsquedas habituales con la sintaxis de Everything).</summary>
    public static List<FavoriteSearch> Defaults(Func<string, string> text) => new()
    {
        new FavoriteSearch { Name = text("fav_big_videos"), Query = "ext:mkv;mp4;avi;mov size:>1gb" },
        new FavoriteSearch { Name = text("fav_today"), Query = "dm:today file:" },
        new FavoriteSearch { Name = text("fav_week"), Query = "dm:7days file:" },
        new FavoriteSearch { Name = text("fav_subtitles"), Query = "ext:srt;ass;ssa;sub;vtt" },
        new FavoriteSearch { Name = text("fav_photos_year"), Query = "ext:jpg;jpeg;png;heic dm:thisyear" },
        new FavoriteSearch { Name = text("fav_empty"), Query = "size:empty file:" },
    };
}
