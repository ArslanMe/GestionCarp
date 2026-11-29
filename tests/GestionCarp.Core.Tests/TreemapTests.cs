using GestionCarp.Core.Search;
using GestionCarp.Core.Tree;

namespace GestionCarp.Core.Tests;

public class TreemapTests
{
    [Fact]
    public void BlocksAreProportionalAndInsideTheBounds()
    {
        using var t = new TempFolder();
        t.File("Series/a.mkv", new string('x', 6000));
        t.File("Series/b.mkv", new string('x', 2000));
        t.File("Fotos/c.jpg", new string('x', 1500));
        t.File("Fotos/d.jpg", new string('x', 500));
        var root = TreeScanner.Scan(t.Path, new TreeScanOptions());
        var bounds = new BlockRect(0, 0, 400, 250);

        var map = TreemapLayout.Layout(root, bounds, minArea: 1);
        Assert.Equal(4, map.Blocks.Count);
        Assert.Equal(bounds.Area, map.Blocks.Sum(b => b.Rect.Area), 3);   // ocupa todo
        foreach (var block in map.Blocks)
        {
            double expected = bounds.Area * block.Node.Size / root.Size;
            Assert.Equal(expected, block.Rect.Area, 3);                   // área proporcional
            Assert.True(block.Rect.X >= -0.001 && block.Rect.Y >= -0.001
                        && block.Rect.X + block.Rect.Width <= 400.001 && block.Rect.Y + block.Rect.Height <= 250.001);
        }

        // Sin solapes: cada punto pertenece a un solo bloque.
        for (int i = 0; i < map.Blocks.Count; i++)
            for (int j = i + 1; j < map.Blocks.Count; j++)
            {
                var a = map.Blocks[i].Rect;
                var b = map.Blocks[j].Rect;
                double overlapW = Math.Min(a.X + a.Width, b.X + b.Width) - Math.Max(a.X, b.X);
                double overlapH = Math.Min(a.Y + a.Height, b.Y + b.Height) - Math.Max(a.Y, b.Y);
                Assert.False(overlapW > 0.001 && overlapH > 0.001, "bloques solapados");
            }

        var biggest = map.Blocks.Single(b => b.Node.Name == "a.mkv");
        Assert.Same(biggest, map.HitTest(biggest.Rect.X + 1, biggest.Rect.Y + 1));
        Assert.Equal(2, map.Folders.Count(f => f.Depth == 1));            // Series y Fotos
        Assert.Equal(GestionCarp.Core.Common.FileCategory.Video, biggest.Category);
    }

    [Fact]
    public void TinyFoldersBecomeASingleBlock()
    {
        using var t = new TempFolder();
        t.File("grande.bin", new string('x', 100_000));
        for (int i = 0; i < 20; i++) t.File($"pequeña/f{i}.txt", "x");
        var root = TreeScanner.Scan(t.Path, new TreeScanOptions());
        var map = TreemapLayout.Layout(root, new BlockRect(0, 0, 100, 100), minArea: 12);
        Assert.Contains(map.Blocks, b => b.Node.Name == "pequeña" && b.Category is null);
        Assert.DoesNotContain(map.Blocks, b => b.Node.Name.StartsWith("f"));

        var file = root.Children.Single(c => c.Name == "pequeña").Children[3];
        var path = TreeNodePaths.PathTo(root, file)!;
        Assert.Equal(new[] { root.Name, "pequeña", file.Name }, path.Select(n => n.Name));
        Assert.Null(TreeNodePaths.PathTo(root.Children.Single(c => c.Name == "pequeña"), root.Children.Single(c => c.Name == "grande.bin")));
    }
}

public class SavedSearchTests
{
    [Fact]
    public void HistoryKeepsFinalQueriesWithoutDuplicates()
    {
        var history = SavedSearches.AddToHistory(null, "lo");
        history = SavedSearches.AddToHistory(history, "lost");          // sustituye a «lo»
        history = SavedSearches.AddToHistory(history, "*.mkv");
        history = SavedSearches.AddToHistory(history, "LOST");          // vuelve arriba, sin repetir
        Assert.Equal(new[] { "LOST", "*.mkv" }, history);
        for (int i = 0; i < 40; i++) history = SavedSearches.AddToHistory(history, "q" + i + "x");
        Assert.Equal(SavedSearches.MaxHistory, history.Count);
    }

    [Fact]
    public void FavoritesAreReplacedByName()
    {
        var list = SavedSearches.SaveFavorite(null, new FavoriteSearch { Name = "Series", Query = "a" });
        list = SavedSearches.SaveFavorite(list, new FavoriteSearch { Name = "series", Query = "b" });
        Assert.Single(list);
        Assert.Equal("b", list[0].Query);
        Assert.Equal(6, SavedSearches.Defaults(k => k).Count);
    }
}
