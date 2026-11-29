using GestionCarp.Core.Tree;

namespace GestionCarp.Core.Tests;

public class SnapshotTests
{
    private static TreeSnapshot Take(TempFolder t, DateTime when)
        => TreeSnapshot.FromTree(TreeScanner.Scan(t.Path, new TreeScanOptions()), includesFiles: true, maxDepth: 0, when);

    [Fact]
    public void DetectsAddedRemovedGrownAndShrunk()
    {
        using var t = new TempFolder();
        t.File("Series/a.mkv", new string('x', 1000));
        t.File("Series/b.mkv", new string('x', 500));
        t.File("Fotos/c.jpg", new string('x', 300));
        var before = Take(t, new DateTime(2026, 1, 1));

        File.WriteAllText(t.Combine("Series/a.mkv"), new string('x', 4000));       // crece
        File.WriteAllText(t.Combine("Series/b.mkv"), new string('x', 100));        // encoge
        File.Delete(t.Combine("Fotos/c.jpg"));                                      // se borra
        t.File("Nuevo/d.zip", new string('x', 2000));                               // nuevo
        var after = Take(t, new DateTime(2026, 2, 1));

        var changes = SnapshotDiff.Compare(before, after);
        Assert.Contains(changes, c => c.RelativePath == Path.Combine("Series", "a.mkv") && c.Kind == ChangeKind.Grown && c.Delta == 3000);
        Assert.Contains(changes, c => c.RelativePath == Path.Combine("Series", "b.mkv") && c.Kind == ChangeKind.Shrunk);
        Assert.Contains(changes, c => c.RelativePath == Path.Combine("Fotos", "c.jpg") && c.Kind == ChangeKind.Removed && c.OldSize == 300);
        Assert.Contains(changes, c => c.RelativePath == "Nuevo" && c.IsDirectory && c.Kind == ChangeKind.Added);
        Assert.Equal(Path.Combine("Series", "a.mkv"), changes.First(c => !c.IsDirectory).RelativePath); // lo que más cambió, primero

        var summary = SnapshotDiff.Summarize(changes, before, after);
        Assert.Equal(1, summary.Added);
        Assert.Equal(2000, summary.AddedBytes);
        Assert.Equal(1, summary.Removed);
        Assert.Equal(2, summary.Changed);
        Assert.Equal(after.Header.TotalSize - before.Header.TotalSize, summary.NetDelta);
        Assert.Equal(4000 + 100 + 2000 - 1800, summary.NetDelta);
    }

    [Fact]
    public void StoreSavesLoadsListsAndSkipsIdenticalSnapshots()
    {
        using var t = new TempFolder();
        using var store = new TempFolder();
        t.File("a.txt", "hola");
        var s = new SnapshotStore(store.Path);

        var first = Take(t, new DateTime(2026, 1, 1, 10, 0, 0));
        Assert.NotNull(s.SaveIfChanged(first));
        Assert.Null(s.SaveIfChanged(Take(t, new DateTime(2026, 1, 2))));   // nada cambió: no se guarda otra

        t.File("b.txt", "adiós");
        Assert.NotNull(s.SaveIfChanged(Take(t, new DateTime(2026, 1, 3))));
        var list = s.List(t.Path);
        Assert.Equal(2, list.Count);
        Assert.Equal(new DateTime(2026, 1, 3), list[0].Taken);              // la más reciente primero
        Assert.Equal(s.List(t.Path + Path.DirectorySeparatorChar).Count, list.Count); // misma carpeta con barra final

        var loaded = TreeSnapshot.Load(list[1].FilePath!);
        Assert.Equal(first.Entries.Count, loaded.Entries.Count);
        Assert.Equal(first.Header.TotalSize, loaded.Header.TotalSize);
        Assert.Empty(SnapshotDiff.Compare(first, loaded));

        for (int i = 0; i < 5; i++) s.Save(Take(t, new DateTime(2026, 3, 1).AddDays(i)), keep: 3);
        Assert.Equal(3, s.List(t.Path).Count);                              // se borran las más antiguas
    }
}
