using GestionCarp.Core.Search;

namespace GestionCarp.Core.Tests;

public class SearchQueryTests
{
    private static bool M(string query, string name, bool dir = false, long size = 0, DateTime? date = null, string? path = null)
        => SearchQuery.Parse(query).IsMatch(name, dir, size, date, path ?? @"C:\x\" + name);

    [Fact]
    public void TextAndOperators()
    {
        Assert.True(M("", "lo que sea.txt"));
        Assert.True(M("serie cap", "Mi Serie - Cap01.mkv"));         // espacio = Y (en cualquier orden)
        Assert.False(M("serie peli", "Mi Serie - Cap01.mkv"));
        Assert.True(M("cap01|cap02", "Cap02.mkv"));                   // | = O
        Assert.True(M("serie !srt", "serie.mkv"));                    // ! = NO
        Assert.False(M("serie !srt", "serie.srt"));
        Assert.True(M("\"mi serie\"", "Mi Serie.mkv"));               // frase con espacio
        Assert.False(M("\"mi serie\"", "Serie Mi.mkv"));
        Assert.True(M("cancion", "Canción.mp3"));                     // sin tildes
        Assert.True(M("CANCIÓN", "cancion.mp3"));
    }

    [Fact]
    public void WildcardsAndPath()
    {
        Assert.True(M("*.mkv", "a.mkv"));
        Assert.False(M("*.mkv", "a.mkv.txt"));                        // el comodín abarca el nombre entero
        Assert.True(M("cap??.mkv", "Cap01.mkv"));
        Assert.True(M(@"\series\", "x.mkv", path: @"D:\Series\Lost\x.mkv"));
        Assert.False(M(@"\series\", "x.mkv", path: @"D:\Peliculas\x.mkv"));
        Assert.True(M(@"\lost *.mkv", "x.mkv", path: @"D:\Series\Lost\x.mkv"));
        Assert.True(M("d:", "x.mkv", path: @"D:\x.mkv"));
        Assert.False(M("d:", "x.mkv", path: @"C:\x.mkv"));
        Assert.True(SearchQuery.Parse("series", matchPath: true).IsMatch("x.mkv", fullPath: @"D:\Series\x.mkv"));
    }

    [Fact]
    public void Functions()
    {
        Assert.True(M("ext:mkv;mp4", "a.MP4"));
        Assert.False(M("ext:mkv;mp4", "a.srt"));
        Assert.True(M("size:>1gb", "a", size: 2L << 30));
        Assert.False(M("size:>1gb", "a", size: 1L << 20));
        Assert.True(M("size:10mb..50mb", "a", size: 20L << 20));
        Assert.True(M("size:<1kb", "a", size: 10));
        Assert.True(M("folder:", "Temporada 1", dir: true));
        Assert.False(M("file:", "Temporada 1", dir: true));
        Assert.True(M("dm:today", "a", date: DateTime.Now));
        Assert.False(M("dm:today", "a", date: DateTime.Now.AddDays(-3)));
        Assert.True(M("dm:7days", "a", date: DateTime.Now.AddDays(-3)));
        Assert.True(M("dm:2024", "a", date: new DateTime(2024, 6, 1)));
        Assert.True(M("dm:2024-06", "a", date: new DateTime(2024, 6, 30)));
        Assert.False(M("dm:>2024", "a", date: new DateTime(2024, 6, 1)));
        Assert.True(M("ext:mkv dm:2024 !sample", "Serie.mkv", date: new DateTime(2024, 1, 2)));
    }
}

public class FileIndexTests
{
    private static string[] Names(FileIndex index, int[] ids) => ids.Select(id => index.Get(id).Name).ToArray();

    [Fact]
    public void BuildsSearchesSortsSavesAndUpdates()
    {
        using var t = new TempFolder();
        t.File("Series/Lost/Lost.S01E01.mkv", new string('x', 300));
        t.File("Series/Lost/Lost.S01E02.mkv", new string('x', 100));
        t.File("Series/Lost/Subs/Lost.S01E01.es.srt");
        t.File("Música/Canción Bonita.mp3", new string('x', 50));
        t.File("notas.txt");

        var index = FileIndex.Build(new[] { t.Path });
        Assert.Equal(9, index.Count); // 5 archivos y 4 carpetas

        // Resultados ya ordenados por nombre.
        Assert.Equal(new[] { "Lost.S01E01.es.srt", "Lost.S01E01.mkv" }, Names(index, index.Search(SearchQuery.Parse("s01e01"))));
        Assert.Equal(new[] { "Canción Bonita.mp3" }, Names(index, index.Search(SearchQuery.Parse("cancion"))));
        Assert.Equal(new[] { "Lost.S01E01.mkv", "Lost.S01E02.mkv" }, Names(index, index.Search(SearchQuery.Parse("*.mkv"))));
        Assert.Equal(new[] { "Lost.S01E01.es.srt" }, Names(index, index.Search(SearchQuery.Parse(@"\subs\ file:"))));
        Assert.Equal(new[] { "Lost", "Música", "Series", "Subs" }, Names(index, index.Search(SearchQuery.Parse("folder:"))));

        var mkv = index.Search(SearchQuery.Parse("ext:mkv"));
        Assert.Equal(new[] { "Lost.S01E02.mkv", "Lost.S01E01.mkv" }, Names(index, index.Sort(mkv, SearchSort.Size, descending: false)));
        var entry = index.Get(mkv[0]);
        Assert.Equal(t.Combine("Series/Lost"), entry.Folder);
        Assert.Equal(300, entry.Size);

        // Guardar y cargar.
        string file = t.Combine("cache/indice.bin");
        index.Save(file);
        var loaded = FileIndex.Load(file)!;
        Assert.Equal(9, loaded.Count);
        Assert.Equal(Names(index, index.Search(SearchQuery.Parse(""))), Names(loaded, loaded.Search(SearchQuery.Parse(""))));

        // Cambios en disco aplicados al índice.
        t.File("Series/Lost/Lost.S01E03.mkv");
        loaded.AddPath(t.Combine("Series/Lost/Lost.S01E03.mkv"));
        t.File("Nueva/Carpeta/dentro.txt");
        loaded.AddPath(t.Combine("Nueva"));
        Assert.Equal(new[] { "Lost.S01E01.mkv", "Lost.S01E02.mkv", "Lost.S01E03.mkv" }, Names(loaded, loaded.Search(SearchQuery.Parse("*.mkv"))));
        Assert.Single(loaded.Search(SearchQuery.Parse("dentro")));

        Directory.Move(t.Combine("Series/Lost"), t.Combine("Series/Perdidos"));
        loaded.RenamePath(t.Combine("Series/Lost"), t.Combine("Series/Perdidos"));
        Assert.Equal(t.Combine("Series/Perdidos"), loaded.Get(loaded.Search(SearchQuery.Parse("s01e02"))[0]).Folder);

        loaded.RemovePath(t.Combine("Series/Perdidos/Subs"));
        Assert.Empty(loaded.Search(SearchQuery.Parse("srt")));
        Assert.Equal(-1, loaded.Find(t.Combine("Series/Perdidos/Subs")));
    }

    [Fact]
    public void WatcherKeepsTheIndexUpToDate()
    {
        using var t = new TempFolder();
        t.File("a.txt");
        var index = FileIndex.Build(new[] { t.Path });
        using var watcher = new IndexWatcher(index);

        t.File("nuevo-archivo.txt");
        Assert.True(WaitFor(() => index.Search(SearchQuery.Parse("nuevo")).Length == 1), "no se detectó el archivo nuevo");

        File.Delete(t.Combine("a.txt"));
        Assert.True(WaitFor(() => index.Search(SearchQuery.Parse("a.txt")).Length == 0), "no se detectó el borrado");
    }

    private static bool WaitFor(Func<bool> condition)
    {
        var limit = DateTime.Now.AddSeconds(10);
        while (DateTime.Now < limit)
        {
            if (condition()) return true;
            Thread.Sleep(100);
        }
        return condition();
    }
}

public class IncrementalSearchTests
{
    [Theory]
    [InlineData("lib", "libs", true)]
    [InlineData("lost s01", "lost s01e02", true)]
    [InlineData("lost", "lost cap", true)]
    [InlineData("libs", "lib", false)]       // borrar letras amplía los resultados
    [InlineData("!lib", "!libs", false)]     // con negación no vale
    [InlineData("*.s", "*.so", false)]       // con comodines no vale
    [InlineData("a", "a|b", false)]
    [InlineData("", "a", false)]
    public void DetectsRefinements(string previous, string next, bool expected)
        => Assert.Equal(expected, SearchQuery.IsRefinement(previous, next));

    [Fact]
    public void SearchingWithinGivesTheSameAsAFullSearch()
    {
        using var t = new TempFolder();
        foreach (var name in new[] { "libssl.so", "libs.txt", "lib.c", "glibc.h", "otro.txt" }) t.File(name);
        var index = FileIndex.Build(new[] { t.Path });
        var lib = index.Search(SearchQuery.Parse("lib"));
        var full = index.Search(SearchQuery.Parse("libs"));
        var within = index.SearchWithin(lib, SearchQuery.Parse("libs"));
        Assert.Equal(full, within);
        Assert.Equal(2, within.Length);
    }
}
