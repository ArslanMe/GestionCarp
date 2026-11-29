using System.IO.Compression;
using System.Text;
using GestionCarp.Core.Search;
using GestionCarp.Core.Tree;
using GestionCarp.Core.Watch;

namespace GestionCarp.Core.Tests;

public class ExportProfileTests
{
    [Fact]
    public void ProfilesAreReplacedByNameAndCompareOptions()
    {
        var list = ExportProfiles.Save(null, new ExportProfile { Name = "Excel", Format = TreeExportFormat.Excel, ShowSizes = true });
        list = ExportProfiles.Save(list, new ExportProfile { Name = "excel", Format = TreeExportFormat.Excel, ShowDates = true });
        Assert.Single(list);
        Assert.True(list[0].ShowDates);
        Assert.False(list[0].ShowSizes);
        Assert.True(list[0].SameOptions(new ExportProfile { Name = "otro", Format = TreeExportFormat.Excel, ShowDates = true }));
        Assert.Equal(5, ExportProfiles.Defaults(k => k).Count);
    }
}

public class WatchCleanupTests
{
    [Fact]
    public void FindsForgottenFilesAndAbandonedDownloads()
    {
        using var t = new TempFolder();
        var now = DateTime.Now;
        void Age(string path, int days) { File.SetCreationTime(path, now.AddDays(-days)); File.SetLastWriteTime(path, now.AddDays(-days)); }

        var old = t.File("Descargas/viejo.zip", "1234"); Age(old, 120);
        var fresh = t.File("Descargas/nuevo.zip", "1"); Age(fresh, 10);
        var partial = t.File("Descargas/peli.mkv.part", "1"); Age(partial, 5);
        var config = t.File("Descargas/desktop.ini", "1"); Age(config, 500);
        var inSub = t.File("Descargas/Sub/viejo2.zip", "1"); Age(inSub, 200);

        var rule = new WatchRule { Folder = t.Combine("Descargas"), CleanupEnabled = true, CleanupDays = 90 };
        var stale = WatchCleanup.FindStale(rule, now);
        Assert.Equal(new[] { old, partial }.OrderBy(p => p), stale.Select(s => s.Path).OrderBy(p => p));
        Assert.True(stale.Single(s => s.Path == partial).IsPartialDownload);
        Assert.True(stale.Single(s => s.Path == old).Days >= 119);

        rule.IncludeSubfolders = true;
        Assert.Contains(WatchCleanup.FindStale(rule, now), s => s.Path == inSub);

        Assert.True(WatchCleanup.IsDue(rule, now));
        rule.LastCleanup = now.AddHours(-2);
        Assert.False(WatchCleanup.IsDue(rule, now));                   // una vez al día
        rule.LastCleanup = now.AddDays(-1);
        Assert.True(WatchCleanup.IsDue(rule, now));
        rule.CleanupEnabled = false;
        Assert.False(WatchCleanup.IsDue(rule, now));
    }
}

public class DocumentSearchTests
{
    private static void Docx(string path, string title, string author)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using var w = new StreamWriter(zip.CreateEntry("docProps/core.xml").Open(), new UTF8Encoding(false));
        w.Write($"""<cp:coreProperties xmlns:cp="x" xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:title>{title}</dc:title><dc:creator>{author}</dc:creator></cp:coreProperties>""");
    }

    [Fact]
    public void FindsDocumentsByTitleAndAuthor()
    {
        using var t = new TempFolder();
        using var store = new TempFolder();
        string a = t.Combine("scan001.docx");
        string b = t.Combine("doc2.docx");
        Docx(a, "Contrato de alquiler", "Ana Pérez");
        Docx(b, "Informe anual", "Luis Gómez");
        t.File("Contrato.txt", "x");                                     // el nombre contiene «contrato», pero no es documento

        var index = FileIndex.Build(new[] { t.Path });
        var catalog = new DocumentCatalog();
        var docs = new[] { a, b }.Select(p => (p, new FileInfo(p).Length, new FileInfo(p).LastWriteTime)).ToList();
        Assert.Equal(2, catalog.Update(docs));
        Assert.Equal(0, catalog.Update(docs));                           // sin cambios: no se vuelve a leer

        string[] Find(string text) => index.Search(SearchQuery.Parse(text, documents: catalog)).Select(id => index.Get(id).Name).ToArray();
        Assert.Equal(new[] { "scan001.docx" }, Find("doc:contrato"));
        Assert.Equal(new[] { "scan001.docx" }, Find("autor:perez"));     // sin tildes
        Assert.Equal(new[] { "doc2.docx" }, Find("titulo:informe"));
        Assert.Empty(Find("titulo:perez"));
        Assert.Equal("Ana Pérez", catalog.Get(a)!.Author);

        string file = Path.Combine(store.Path, "docs.bin");
        catalog.Save(file);
        var loaded = DocumentCatalog.Load(file);
        Assert.Equal(2, loaded.Count);
        Assert.Equal(new[] { "doc2.docx" }, index.Search(SearchQuery.Parse("doc:gomez", documents: loaded)).Select(id => index.Get(id).Name));

        File.Delete(b);
        loaded.Update(docs.Take(1).ToList());
        Assert.Equal(1, loaded.Count);                                   // lo borrado se olvida
    }
}
