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

public class IndexRefreshTests
{
    private static bool Has(FileIndex index, string path) => index.Find(path) >= 0;

    [Fact]
    public void RefreshOnlyRereadsChangedFoldersAndMatchesAFullScan()
    {
        using var t = new TempFolder();
        t.File("a/uno.txt");
        t.File("a/dos.txt");
        t.File("b/tres.txt");
        t.File("b/sub/cuatro.txt");
        var index = FileIndex.Build(new[] { t.Path }, new[] { "node_modules" });

        File.Delete(t.Combine("a/dos.txt"));
        t.File("a/cinco.txt");
        File.Move(t.Combine("b/tres.txt"), t.Combine("b/TRES-renombrado.txt"));
        t.File("nueva/honda/seis.txt");
        t.File("a/node_modules/x.js");
        Directory.Delete(t.Combine("b/sub"), recursive: true);

        var result = index.Refresh(new[] { "node_modules" });

        Assert.True(result.HasChanges);
        Assert.False(Has(index, t.Combine("a/dos.txt")));
        Assert.True(Has(index, t.Combine("a/cinco.txt")));
        Assert.False(Has(index, t.Combine("b/tres.txt")));
        Assert.True(Has(index, t.Combine("b/TRES-renombrado.txt")));
        Assert.True(Has(index, t.Combine("nueva/honda/seis.txt")));
        Assert.False(Has(index, t.Combine("a/node_modules")));
        Assert.False(Has(index, t.Combine("b/sub/cuatro.txt")));

        // El resultado coincide con recorrer todo de nuevo, y aparece en las búsquedas en orden.
        var full = FileIndex.Build(new[] { t.Path }, new[] { "node_modules" });
        Assert.Equal(full.Count, index.Count);
        var names = index.Search(SearchQuery.Parse("file:")).Select(id => index.Get(id).Name).ToList();
        Assert.Equal(full.Search(SearchQuery.Parse("file:")).Select(id => full.Get(id).Name).ToList(), names);
    }

    [Fact]
    public void RefreshWithoutChangesTouchesNothing()
    {
        using var t = new TempFolder();
        t.File("a/uno.txt");
        var index = FileIndex.Build(new[] { t.Path });
        // En NTFS la fecha de una subcarpeta que da el listado de su carpeta puede ir atrasada: el primer
        // repaso puede volver a leerla (sin añadir ni quitar nada) y guarda la fecha real.
        var first = index.Refresh(Array.Empty<string>());
        Assert.Equal(0, first.Added);
        Assert.Equal(0, first.Removed);
        var result = index.Refresh(Array.Empty<string>());
        Assert.False(result.HasChanges); // puede releer carpetas recién cambiadas, pero sin añadir ni quitar nada
        Assert.Equal(2, result.FoldersChecked); // la raíz y «a»
    }

    [Fact]
    public void RefreshSeesChangesThatKeptTheSameFolderDate()
    {
        // Un cambio en el mismo «salto» del reloj del sistema de archivos no mueve la fecha de la carpeta.
        using var t = new TempFolder();
        t.File("a/uno.txt");
        var date = Directory.GetLastWriteTime(t.Combine("a"));
        var index = FileIndex.Build(new[] { t.Path });
        t.File("a/dos.txt");
        Directory.SetLastWriteTime(t.Combine("a"), date);

        index.Refresh(Array.Empty<string>());
        Assert.True(index.Find(t.Combine("a/dos.txt")) >= 0);
    }

    [Fact]
    public void LastFullScanSurvivesSaveAndRefreshDoesNotChangeIt()
    {
        using var t = new TempFolder();
        t.File("a/uno.txt");
        var index = FileIndex.Build(new[] { t.Path });
        var fullScan = index.LastFullScan;
        t.File("a/dos.txt");
        index.Refresh(Array.Empty<string>());
        Assert.Equal(fullScan, index.LastFullScan);

        string file = Path.Combine(t.Path, "..", Path.GetFileName(t.Path) + ".bin");
        try
        {
            index.Save(file);
            var loaded = FileIndex.Load(file)!;
            Assert.Equal(fullScan, loaded.LastFullScan);
            Assert.True(loaded.Find(t.Combine("a/dos.txt")) >= 0);
        }
        finally { File.Delete(file); }
    }
}

public class ParallelScanTests
{
    [Fact]
    public void ParallelScanKeepsTotalsAndOrder()
    {
        using var t = new TempFolder();
        for (int d = 0; d < 12; d++)
            for (int f = 0; f < 15; f++)
                t.File($"carpeta {d}/sub {f % 3}/archivo {f}.txt", new string('x', d + f));
        var root = GestionCarp.Core.Tree.TreeScanner.Scan(t.Path, new GestionCarp.Core.Tree.TreeScanOptions { IncludeFiles = true });

        Assert.Equal(12 * 15, root.FileCount);
        Assert.Equal(12 + 12 * 3, root.FolderCount);
        Assert.Equal(Enumerable.Range(0, 12).Sum(d => Enumerable.Range(0, 15).Sum(f => (long)(d + f))), root.Size);
        // Orden natural: «carpeta 2» antes que «carpeta 10».
        Assert.Equal(Enumerable.Range(0, 12).Select(d => $"carpeta {d}"), root.Children.Select(c => c.Name));
    }

    [Fact]
    public void CancellingAParallelScanThrowsOperationCanceled()
    {
        using var t = new TempFolder();
        for (int d = 0; d < 5; d++) t.File($"c{d}/a.txt");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            GestionCarp.Core.Tree.TreeScanner.Scan(t.Path, new GestionCarp.Core.Tree.TreeScanOptions(), null, cts.Token));
    }
}

public class DuplicateCacheTests
{
    [Fact]
    public void CacheAvoidsRereadingAndNoticesChanges()
    {
        using var t = new TempFolder();
        string big = new string('a', 200_000);
        t.File("a/grande.bin", big);
        t.File("b/grande-copia.bin", big);
        t.File("a/distinto-al-final.bin", big[..^1] + "b"); // mismo comienzo, distinto final
        t.File("a/peque.txt", "hola");
        t.File("b/peque-copia.txt", "hola");
        string cachePath = Path.Combine(t.Path, "cache", "huellas.bin");
        var options = new GestionCarp.Core.Duplicates.DuplicateOptions { HashCachePath = cachePath, ExcludePatterns = new() { "cache" } };

        var first = GestionCarp.Core.Duplicates.DuplicateFinder.Find(new[] { t.Path }, options);
        Assert.Equal(2, first.Count);
        Assert.All(first, g => Assert.Equal(2, g.Files.Count));
        Assert.True(File.Exists(cachePath));

        // Segunda vez: todo sale de la caché.
        var cache = GestionCarp.Core.Common.HashCache.Load(cachePath);
        Assert.True(cache.Count >= 5);
        var second = GestionCarp.Core.Duplicates.DuplicateFinder.Find(new[] { t.Path }, options);
        Assert.Equal(first.Select(g => g.Hash), second.Select(g => g.Hash));

        // Si un archivo cambia (otra fecha), se vuelve a leer y deja de ser duplicado.
        File.WriteAllText(t.Combine("b/grande-copia.bin"), big[..^1] + "c");
        File.SetLastWriteTime(t.Combine("b/grande-copia.bin"), DateTime.Now.AddMinutes(1));
        var third = GestionCarp.Core.Duplicates.DuplicateFinder.Find(new[] { t.Path }, options);
        Assert.Single(third);
        Assert.Equal(4, third[0].Size);
    }

    [Fact]
    public void CacheReturnsStoredHashOnlyWhenSizeAndDateMatch()
    {
        var cache = new GestionCarp.Core.Common.HashCache();
        var date = new DateTime(2026, 1, 1);
        Assert.Equal("A", cache.GetOrCompute("/x", 10, date, true, () => "A"));
        Assert.Equal("A", cache.GetOrCompute("/x", 10, date, true, () => "B"));
        Assert.Equal("C", cache.GetOrCompute("/x", 11, date, true, () => "C"));
        Assert.Equal("D", cache.GetOrCompute("/x", 11, date, false, () => "D")); // comienzo y completa van aparte
        Assert.Equal(1, cache.Hits);
        Assert.Equal(3, cache.Computed);
    }
}

[Collection("TextExtractor")]
public class ContentCompactionTests
{
    [Fact]
    public void RereadingDocumentsDoesNotLeaveGarbageAndSearchStillWorks()
    {
        using var t = new TempFolder();
        var files = Enumerable.Range(0, 600)
            .Select(i => t.File($"d{i}.txt", i % 2 == 0 ? $"contrato numero{i}" : $"factura numero{i}"))
            .ToList();
        List<(string, long, DateTime)> Snapshot(int seconds) => files.Select(f => (f, new FileInfo(f).Length, File.GetLastWriteTime(f).AddSeconds(seconds))).ToList();
        var index = new ContentIndex();
        index.Update(Snapshot(0));
        index.Update(Snapshot(1)); // como si se hubieran editado todos

        Assert.Equal(0, index.DeadDocuments);
        Assert.Equal(600, index.Count);
        Assert.Equal(600, index.WithText);
        Assert.Equal(300, index.FindPaths("contrato").Count);
        Assert.Equal(11, index.FindPaths("numero17").Count); // numero17 y numero170…179 (busca partes de palabra)
    }

    [Fact]
    public void ContentSearchStillMatchesTheWholePath()
    {
        using var t = new TempFolder();
        string a = t.File("uno/informe.txt", "alquiler del piso");
        t.File("dos/informe.txt", "otra cosa");
        var content = new ContentIndex();
        content.Update(new[] { a, t.Combine("dos/informe.txt") }.Select(f => (f, new FileInfo(f).Length, File.GetLastWriteTime(f))).ToList());
        var index = FileIndex.Build(new[] { t.Path });
        var ids = index.Search(SearchQuery.Parse("contenido:alquiler", providers: new SearchProviders { Content = content }));
        Assert.Equal(a, Assert.Single(ids.Select(id => index.Get(id).FullPath)));
    }
}

public class WatchLimitTests
{
    [Fact]
    public void CountsFoldersAndChecksTheLinuxLimit()
    {
        using var t = new TempFolder();
        t.File("a/b/c.txt");
        t.File("d/e.txt");
        var index = FileIndex.Build(new[] { t.Path });
        Assert.Equal(4, index.FolderCount); // raíz, a, a/b y d

        Assert.True(IndexWatcher.FitsWatchLimit(10));
        if (IndexWatcher.LinuxWatchLimit() is { } limit)
        {
            Assert.True(IndexWatcher.FitsWatchLimit((int)(limit * 0.5)));
            Assert.False(IndexWatcher.FitsWatchLimit(limit));
        }
        else Assert.True(IndexWatcher.FitsWatchLimit(int.MaxValue)); // fuera de Linux no hay límite
    }
}
