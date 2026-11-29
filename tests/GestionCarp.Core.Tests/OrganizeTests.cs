using GestionCarp.Core.Organize;
using GestionCarp.Core.Rename;
using GestionCarp.Core.Search;

namespace GestionCarp.Core.Tests;

public class IndexSetTests
{
    [Fact]
    public void SearchesSeveralDrivesAsOne()
    {
        using var a = new TempFolder();
        using var b = new TempFolder();
        a.File("Beta.mkv"); a.File("Delta.mkv"); a.File("nota.txt");
        b.File("Alfa.mkv"); b.File("Gamma.mkv");
        var set = new IndexSet(new[] { FileIndex.Build(new[] { a.Path }), FileIndex.Build(new[] { b.Path }) });

        Assert.Equal(5, set.Count);
        var mkv = set.Search(SearchQuery.Parse("*.mkv"));
        Assert.Equal(new[] { "Alfa.mkv", "Beta.mkv", "Delta.mkv", "Gamma.mkv" }, mkv.Select(id => set.Get(id).Name)); // mezclados en orden
        Assert.Equal(b.Path, set.Get(mkv[0]).Folder);

        var refined = set.SearchWithin(mkv, SearchQuery.Parse("*.mkv ta"));
        Assert.Equal(new[] { "Beta.mkv", "Delta.mkv" }, refined.Select(id => set.Get(id).Name));
        Assert.Equal(new[] { "Gamma.mkv", "Delta.mkv", "Beta.mkv", "Alfa.mkv" },
            set.Sort(mkv, SearchSort.Name, descending: true).Select(id => set.Get(id).Name));
    }

    [Theory]
    [InlineData("lost s01", "Lost.S01E02.mkv", "[Lost].[S01]E02.mkv")]
    [InlineData("cancion", "Mi Canción.mp3", "Mi [Canción].mp3")]
    [InlineData("*.mkv", "Cap01.mkv", "Cap01[.mkv]")]
    [InlineData("cap !mkv", "Cap01.srt", "[Cap]01.srt")]
    [InlineData("a", "Banana", "B[a]n[a]n[a]")]
    public void HighlightsMatches(string query, string name, string expected)
    {
        var ranges = SearchQuery.Parse(query).Highlights(name);
        string marked = name;
        foreach (var (start, length) in ranges.OrderByDescending(r => r.Start))
            marked = marked[..start] + "[" + marked.Substring(start, length) + "]" + marked[(start + length)..];
        Assert.Equal(expected, marked);
    }
}

public class OrganizeTests
{
    private static string File(TempFolder t, string relative, DateTime date)
    {
        string path = t.File(relative);
        System.IO.File.SetLastWriteTime(path, date);
        return path;
    }

    [Fact]
    public void PlansByDateTypeAndExtensionWithConflicts()
    {
        using var t = new TempFolder();
        var photo = File(t, "Fotos/IMG_1.jpg", new DateTime(2023, 7, 15));
        var other = File(t, "Fotos/Sub/IMG_1.jpg", new DateTime(2023, 7, 20)); // mismo nombre, mismo mes
        var clip = File(t, "Fotos/clip.mp4", new DateTime(2024, 1, 2));
        File(t, "Fotos/2023/07/IMG_1.jpg", new DateTime(2023, 7, 1)); // ya existe en el destino

        var files = new[] { photo, other, clip };
        var plan = Organizer.Plan(files, new OrganizeOptions { Destination = t.Combine("Fotos"), Template = "{año}/{mes}" });
        var byName = plan.ToDictionary(p => p.Source);
        Assert.Equal(t.Combine("Fotos/2023/07/IMG_1 (2).jpg"), byName[photo].Target);
        Assert.Equal(t.Combine("Fotos/2023/07/IMG_1 (3).jpg"), byName[other].Target);
        Assert.Equal(OrganizeStatus.Renamed, byName[other].Status);
        Assert.Equal(t.Combine("Fotos/2024/01/clip.mp4"), byName[clip].Target);

        var skip = Organizer.Plan(files, new OrganizeOptions { Destination = t.Combine("Fotos"), NumberConflicts = false });
        Assert.Equal(OrganizeStatus.Skipped, skip.Single(p => p.Source == photo).Status);

        var byType = Organizer.Plan(files, new OrganizeOptions { Destination = t.Path, Template = "{tipo}/{ext}" });
        Assert.Equal(t.Combine("Vídeos/MP4/clip.mp4"), byType.Single(p => p.Source == clip).Target);

        // Los archivos que ya están donde toca no se mueven.
        var inPlace = Organizer.Plan(new[] { clip }, new OrganizeOptions { Destination = t.Path, Template = "Fotos" });
        Assert.Equal(OrganizeStatus.InPlace, inPlace[0].Status);
    }

    [Fact]
    public void UsesThePhotoDateFromExif()
    {
        using var t = new TempFolder();
        string photo = t.Combine("IMG.jpg");
        System.IO.File.WriteAllBytes(photo, MetadataTests.Jpeg()); // EXIF: 15/07/2023
        System.IO.File.SetLastWriteTime(photo, new DateTime(2025, 1, 1));
        Assert.Equal("2023/07", Organizer.ResolveFolder(photo, new OrganizeOptions { Template = "{año}/{mes}" }));
        Assert.Equal("2025/01", Organizer.ResolveFolder(photo, new OrganizeOptions { Template = "{año}/{mes}", UseMediaDate = false }));
        Assert.Equal("Canon EOS 80D", Organizer.ResolveFolder(photo, new OrganizeOptions { Template = "{camara}" }));
    }

    [Fact]
    public void MovesRemovesEmptyFoldersAndUndoes()
    {
        using var t = new TempFolder();
        var a = File(t, "Desorden/viaje/a.jpg", new DateTime(2022, 3, 5));
        var b = File(t, "Desorden/b.mp4", new DateTime(2023, 12, 24));
        var plan = Organizer.Plan(new[] { a, b }, new OrganizeOptions { Destination = t.Combine("Orden"), Template = "{año}/{mes}" });

        var result = Organizer.Execute(plan, OrganizeAction.Move, t.Combine("Desorden"), removeEmptyFolders: true, "organizar");
        Assert.True(result.Success, result.Error);
        Assert.True(System.IO.File.Exists(t.Combine("Orden/2022/03/a.jpg")));
        Assert.True(System.IO.File.Exists(t.Combine("Orden/2023/12/b.mp4")));
        Assert.False(Directory.Exists(t.Combine("Desorden/viaje"))); // quedó vacía y se borró
        Assert.True(Directory.Exists(t.Combine("Desorden")));        // la raíz no se toca

        var history = new UndoHistory();
        history.Push(result.Batch!);
        var undo = history.UndoLast();
        Assert.True(undo.Success, undo.Error);
        Assert.True(System.IO.File.Exists(a));
        Assert.True(System.IO.File.Exists(b));
        Assert.False(Directory.Exists(t.Combine("Orden"))); // las carpetas creadas se retiran
    }

    [Fact]
    public void CopiesAndUndoes()
    {
        using var t = new TempFolder();
        var a = File(t, "a.jpg", new DateTime(2022, 3, 5));
        var plan = Organizer.Plan(new[] { a }, new OrganizeOptions { Destination = t.Combine("Copia"), Template = "{año}" });
        var result = Organizer.Execute(plan, OrganizeAction.Copy, t.Path, removeEmptyFolders: false, "copiar");
        Assert.True(result.Success, result.Error);
        Assert.True(System.IO.File.Exists(t.Combine("Copia/2022/a.jpg")));
        Assert.True(System.IO.File.Exists(a));

        var history = new UndoHistory();
        history.Push(result.Batch!);
        Assert.True(history.UndoLast().Success);
        Assert.False(Directory.Exists(t.Combine("Copia")));
    }
}
