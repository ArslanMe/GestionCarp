using GestionCarp.Core.Cleanup;
using GestionCarp.Core.Duplicates;
using GestionCarp.Core.Tree;

namespace GestionCarp.Core.Tests;

public class CleanupTests
{
    private static List<CleanupItem> Analyze(TempFolder t, CleanupOptions? options = null)
    {
        var root = TreeScanner.Scan(t.Path, new TreeScanOptions { IncludeHidden = true });
        return CleanupAdvisor.Analyze(root, options ?? new CleanupOptions(), DateTime.Now);
    }

    private static void Age(string path, int days)
    {
        if (Directory.Exists(path)) Directory.SetLastWriteTime(path, DateTime.Now.AddDays(-days));
        else File.SetLastWriteTime(path, DateTime.Now.AddDays(-days));
    }

    [Fact]
    public void FindsEachKindOfLeftover()
    {
        using var t = new TempFolder();
        string content = new string('x', 1500);
        var original = t.File("Fotos/vacaciones.jpg", content);
        var copy = t.File("Descargas/vacaciones (2).jpg", content);
        Age(original, 400);
        t.File("Descargas/~$informe.docx", "x");
        t.File("Descargas/notas.bak", "x");
        Age(t.File("Descargas/peli.mkv.crdownload", "x"), 10);
        t.File("Descargas/reciente.part", "x");                       // descarga en curso: no se toca
        t.File("Descargas/serie.zip", new string('z', 100));
        t.File("Descargas/serie/cap1.mkv", new string('v', 500));      // ya descomprimido
        Age(t.File("Descargas/setup.msi", "x"), 90);
        Age(t.File("Programa/app.exe", "x"), 90);                      // carpeta de programa (tiene .dll)
        t.File("Programa/core.dll", "x");
        t.Dir("Vacía/Sub/Más");
        t.Dir("ConOculto");
        var hidden = t.File("ConOculto/.config", "x");                 // archivo oculto: la carpeta NO está vacía
        Age(t.File("Viejo/grande.iso", new string('g', 3000)), 800);

        var items = Analyze(t, new CleanupOptions { LargeFileMin = 2000 });
        CleanupItem Item(string relative)
            => items.SingleOrDefault(i => i.Path == t.Combine(relative))
               ?? throw new Xunit.Sdk.XunitException(relative + " no está en: " + string.Join(" | ", items.Select(i => $"{i.Kind}:{i.Path}")));

        Assert.Equal(CleanupKind.Duplicates, Item("Descargas/vacaciones (2).jpg").Kind);   // se queda el original
        Assert.DoesNotContain(items, i => i.Path == original);
        Assert.True(Item("Descargas/~$informe.docx").Recommended, Item("Descargas/~$informe.docx").ToString());
        Assert.False(Item("Descargas/notas.bak").Recommended);
        Assert.Equal(CleanupKind.PartialDownloads, Item("Descargas/peli.mkv.crdownload").Kind);
        Assert.DoesNotContain(items, i => i.Path.EndsWith("reciente.part"));
        Assert.Equal(CleanupKind.Extracted, Item("Descargas/serie.zip").Kind);
        Assert.Equal(CleanupKind.Installers, Item("Descargas/setup.msi").Kind);
        Assert.DoesNotContain(items, i => i.Path.EndsWith("app.exe"));
        Assert.Equal(CleanupKind.EmptyFolders, Item("Vacía").Kind);
        Assert.DoesNotContain(items, i => i.Path.Contains("Sub"));                        // solo la carpeta de arriba
        Assert.DoesNotContain(items, i => i.Path.StartsWith(t.Combine("ConOculto")));
        Assert.True(File.Exists(hidden));
        Assert.Equal(CleanupKind.Installers, Item("Viejo/grande.iso").Kind);              // una sola sugerencia por archivo

        // Nada se borra al analizar.
        Assert.True(File.Exists(copy));
    }

    [Fact]
    public void KeeperPrefersTheOriginalNotTheCopy()
    {
        var now = DateTime.Now;
        var files = new List<DuplicateFile>
        {
            new(@"C:\Fotos\foto - copia.jpg", 10, now.AddDays(-30)),
            new(@"C:\Fotos\Backup\foto.jpg", 10, now.AddDays(-5)),
            new(@"C:\Fotos\foto (2).jpg", 10, now.AddDays(-40)),
        };
        Assert.Equal(@"C:\Fotos\Backup\foto.jpg", CleanupAdvisor.PickKeeper(files).Path);
        Assert.True(CleanupAdvisor.LooksLikeCopy("Copia de informe.docx"));
        Assert.True(CleanupAdvisor.LooksLikeCopy("informe - Copy (3).docx"));
        Assert.False(CleanupAdvisor.LooksLikeCopy("Capítulo (2010).mkv"));
    }
}
