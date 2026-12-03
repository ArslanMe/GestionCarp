using GestionCarp.Core.Content;
using GestionCarp.Core.Search;

namespace GestionCarp.Core.Tests;

public class PerformanceTests
{
    [Fact]
    public void WatcherIgnoresExcludedAndHiddenFolders()
    {
        using var t = new TempFolder();
        t.File("docs/a.txt");
        var index = FileIndex.Build(new[] { t.Path });
        string cache = Path.Combine(t.Path, "cache");
        using var watcher = new IndexWatcher(index, new[] { "node_modules", cache }, skipHidden: true);

        Assert.True(watcher.IsIgnored(Path.Combine(t.Path, "proyecto", "node_modules", "x.js")));
        Assert.True(watcher.IsIgnored(Path.Combine(cache, "algo.bin")));
        Assert.True(watcher.IsIgnored(cache));
        Assert.True(watcher.IsIgnored(Path.Combine(t.Path, ".local", "share", "x")));
        Assert.False(watcher.IsIgnored(Path.Combine(t.Path, "cachearchivo.txt")));
        Assert.False(watcher.IsIgnored(Path.Combine(t.Path, "docs", "b.txt")));
    }

    [Fact]
    public async Task ReadsDoNotWaitForEachOther()
    {
        using var t = new TempFolder();
        for (int i = 0; i < 200; i++) t.File($"carpeta{i % 10}/archivo{i}.txt");
        var index = FileIndex.Build(new[] { t.Path });
        string save = Path.Combine(t.Path, "indice.bin");

        // Buscar, mostrar filas y guardar a la vez, mientras llegan cambios: sin bloqueos ni errores.
        var tasks = new List<Task>
        {
            Task.Run(() => { for (int i = 0; i < 20; i++) index.Save(save); }),
            Task.Run(() => { for (int i = 0; i < 200; i++) Assert.NotEmpty(index.Search(SearchQuery.Parse("archivo"))); }),
            Task.Run(() => { for (int i = 0; i < 200; i++) _ = index.Get(i % 50).FullPath; }),
            Task.Run(() => { for (int i = 0; i < 20; i++) index.AddPath(t.File($"nuevo/n{i}.txt")); }),
        };
        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(30));
        for (int i = 0; i < 20; i++) Assert.True(index.Find(t.Combine($"nuevo/n{i}.txt")) >= 0);
        Assert.NotNull(FileIndex.Load(save));
    }

    [Fact]
    public void ContentIndexCountsDocumentsWithTextIncrementally()
    {
        using var t = new TempFolder();
        string a = t.File("a.txt", "alquiler del piso");
        string b = t.File("b.txt", "");
        var content = new ContentIndex();
        content.Update(new[] { (a, new FileInfo(a).Length, File.GetLastWriteTime(a)), (b, 0L, File.GetLastWriteTime(b)) });
        Assert.Equal(2, content.Count);
        Assert.Equal(1, content.WithText);

        content.Update(new[] { (b, 0L, File.GetLastWriteTime(b)) }); // «a» ya no está
        Assert.Equal(0, content.WithText);

        string saved = Path.Combine(t.Path, "c.bin");
        content.Update(new[] { (a, new FileInfo(a).Length, File.GetLastWriteTime(a)) });
        content.Save(saved);
        Assert.Equal(1, ContentIndex.Load(saved).WithText);
    }
}
